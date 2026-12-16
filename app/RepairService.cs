using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace DlrowOptimizer;

/// <summary>
/// Um passo do andamento. <see cref="Percent"/> é nulo enquanto a ferramenta não informa quanto falta.
/// </summary>
public sealed record RepairProgressUpdate(string Message, double? Percent);

public sealed record RepairResult(bool Success, int ExitCode, string Message);

/// <summary>
/// Reparos que o próprio Windows oferece: SFC, DISM e CHKDSK com andamento em tempo real,
/// e as redefinições do Windows Update, da Microsoft Store e do spooler de impressão.
///
/// Regras:
/// * o <see cref="CancellationToken"/> encerra o processo e os filhos dele pelo ProcessRunner;
/// * o <c>sfc.exe</c> escreve em UTF-16LE e o DISM e o CHKDSK no code page OEM do console;
/// * o veredito vem do código de saída. A frase mostrada é a que a ferramenta imprimiu, no
///   idioma do Windows, e não uma tradução adivinhada a partir de trechos do texto.
/// </summary>
public sealed class RepairService
{
    private const int ServiceTimeoutMs = 90_000;

    private const int StoreResetTimeoutMs = 120_000;

    /// <summary>Executa <c>sfc /scannow</c>. Sem limite de tempo: a varredura pode passar de 20 minutos.</summary>
    public Task<RepairResult> RunSfcAsync(IProgress<RepairProgressUpdate> progress, CancellationToken cancellationToken = default) =>
        RunToolAsync("sfc.exe", "/scannow", "SFC", Encoding.Unicode, progress, DescribeServicingResult, cancellationToken);

    /// <summary>Executa <c>DISM /Online /Cleanup-Image /RestoreHealth</c>.</summary>
    public Task<RepairResult> RunDismAsync(IProgress<RepairProgressUpdate> progress, CancellationToken cancellationToken = default) =>
        RunToolAsync("DISM.exe", "/Online /Cleanup-Image /RestoreHealth", "DISM", ProcessRunner.ConsoleEncoding, progress, DescribeServicingResult, cancellationToken);

    /// <summary>
    /// Executa <c>chkdsk /scan</c> na unidade do sistema: verificação com o Windows em uso,
    /// que não bloqueia a unidade. O que ela não resolve assim fica indicado no código de saída.
    /// </summary>
    public Task<RepairResult> ScanSystemDriveAsync(IProgress<RepairProgressUpdate> progress, CancellationToken cancellationToken = default)
    {
        var drive = SystemDrive;
        return RunToolAsync("chkdsk.exe", $"{drive} /scan", "CHKDSK", ProcessRunner.ConsoleEncoding, progress,
            (_, exitCode, _) => DescribeDiskScan(drive, exitCode), cancellationToken);
    }

    /// <summary>
    /// Para os serviços de atualização, guarda a pasta SoftwareDistribution com outro nome e
    /// liga os serviços de novo. Os serviços voltam a ser ligados mesmo quando a pasta não pôde
    /// ser renomeada: uma falha no meio não pode deixar o Windows Update desligado.
    /// </summary>
    public async Task<RepairResult> ResetWindowsUpdateAsync(IProgress<RepairProgressUpdate> progress, CancellationToken cancellationToken = default)
    {
        if (!ProcessRunner.IsAdministrator()) return NeedsAdministrator();

        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution");
        var backup = $"{cache}.dlrow-backup-{DateTime.Now:yyyyMMddHHmmss}";

        progress.Report(new RepairProgressUpdate("Parando os serviços de atualização", null));
        var stopped = await ProcessRunner.RunPowerShellAsync("Stop-Service -Name wuauserv, bits -Force", elevated: true, ServiceTimeoutMs, cancellationToken).ConfigureAwait(false);

        var renamed = false;
        var renameFailed = false;
        if (stopped.Success && !cancellationToken.IsCancellationRequested)
        {
            progress.Report(new RepairProgressUpdate("Guardando a pasta antiga", null));
            try
            {
                if (Directory.Exists(cache))
                {
                    Directory.Move(cache, backup);
                    renamed = true;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warning("A pasta SoftwareDistribution não foi renomeada", exception.Message);
                renameFailed = true;
            }
        }

        // Sem o token de cancelamento: religar os serviços é a parte que não pode ser pulada.
        progress.Report(new RepairProgressUpdate("Ligando os serviços de atualização", null));
        var started = await ProcessRunner.RunPowerShellAsync("Start-Service -Name bits, wuauserv", elevated: true, ServiceTimeoutMs, CancellationToken.None).ConfigureAwait(false);
        var restart = started.Success ? string.Empty : " Os serviços de atualização não voltaram a iniciar; reinicie o computador.";

        if (!stopped.Success)
            return new RepairResult(false, stopped.ExitCode, $"O Windows não parou os serviços de atualização, e a pasta ficou como estava.{restart}");
        if (renameFailed)
            return new RepairResult(false, -1, $"A pasta SoftwareDistribution está em uso por outro programa e ficou como estava. Reinicie o computador e tente de novo.{restart}");
        if (!started.Success)
            return new RepairResult(false, started.ExitCode, $"A pasta antiga foi guardada em {backup}.{restart}");
        return renamed
            ? new RepairResult(true, 0, $"Windows Update redefinido. A pasta antiga ficou em {backup}; apague quando as atualizações voltarem a funcionar.")
            : new RepairResult(true, 0, "A pasta SoftwareDistribution não existia. Os serviços de atualização foram reiniciados.");
    }

    /// <summary>Executa o <c>WSReset</c>, que limpa o cache da Microsoft Store e abre a Store ao terminar.</summary>
    public async Task<RepairResult> ResetStoreCacheAsync(IProgress<RepairProgressUpdate> progress, CancellationToken cancellationToken = default)
    {
        progress.Report(new RepairProgressUpdate("Limpando o cache da Store", null));
        var result = await ProcessRunner.RunCommandAsync("wsreset.exe", string.Empty, elevated: false, StoreResetTimeoutMs, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.Success) return new RepairResult(true, 0, "Cache da Microsoft Store redefinido.");
        if (!result.Started) return new RepairResult(false, -1, "O WSReset não existe neste Windows ou não pôde ser iniciado.");
        return result.TimedOut
            ? new RepairResult(false, -1, "O WSReset não terminou em 2 minutos e foi encerrado.")
            : new RepairResult(false, result.ExitCode, $"O WSReset terminou com o código {FormatExitCode(result.ExitCode)}.");
    }

    /// <summary>Para e inicia o serviço de impressão, esperando cada etapa terminar.</summary>
    public async Task<RepairResult> RestartPrintSpoolerAsync(IProgress<RepairProgressUpdate> progress, CancellationToken cancellationToken = default)
    {
        if (!ProcessRunner.IsAdministrator()) return NeedsAdministrator();

        progress.Report(new RepairProgressUpdate("Reiniciando o serviço de impressão", null));
        var result = await ProcessRunner.RunPowerShellAsync("Restart-Service -Name Spooler -Force", elevated: true, ServiceTimeoutMs, cancellationToken).ConfigureAwait(false);
        return result.Success
            ? new RepairResult(true, 0, "Spooler de impressão reiniciado.")
            : new RepairResult(false, result.ExitCode, "O Windows não reiniciou o spooler de impressão. Confira se o serviço Spooler de Impressão não está desativado.");
    }

    private static string SystemDrive
    {
        get
        {
            var drive = Environment.GetEnvironmentVariable("SystemDrive");
            return string.IsNullOrWhiteSpace(drive) ? "C:" : drive.Trim();
        }
    }

    private static RepairResult NeedsAdministrator() =>
        new(false, -1, "Este reparo precisa do Aetheris aberto como administrador.");

    private static async Task<RepairResult> RunToolAsync(
        string fileName,
        string arguments,
        string label,
        Encoding encoding,
        IProgress<RepairProgressUpdate> progress,
        Func<string, int, string?, string> describe,
        CancellationToken cancellationToken)
    {
        if (!ProcessRunner.IsAdministrator()) return NeedsAdministrator();

        progress.Report(new RepairProgressUpdate($"Iniciando o {label}", null));
        var tracker = new ProgressTracker(progress);

        var result = await ProcessRunner.RunStreamingAsync(
            fileName,
            arguments,
            tracker.Report,
            timeoutMs: Timeout.Infinite,
            encoding: encoding,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!result.Started)
            return new RepairResult(false, -1, $"O Windows não iniciou o {label}.");
        if (cancellationToken.IsCancellationRequested)
            return new RepairResult(false, -1, $"{label} cancelado antes de terminar.");

        return new RepairResult(result.ExitCode == 0, result.ExitCode, describe(label, result.ExitCode, tracker.Summary));
    }

    /// <summary>SFC e DISM: a frase final da própria ferramenta, com o código quando ela falhou.</summary>
    private static string DescribeServicingResult(string label, int exitCode, string? summary)
    {
        if (exitCode == 0) return summary ?? $"O {label} terminou sem erros.";
        var code = $"O {label} terminou com o código {FormatExitCode(exitCode)}.";
        return summary is null ? code : $"{code} {summary}";
    }

    /// <summary>Códigos de saída documentados do CHKDSK: 0 sem erros, 1 corrigidos, 2 e 3 pendências que só /f resolve.</summary>
    private static string DescribeDiskScan(string drive, int exitCode) => exitCode switch
    {
        0 => $"A unidade {drive} não tem erros no sistema de arquivos.",
        1 => $"O CHKDSK encontrou erros na unidade {drive} e os corrigiu.",
        _ => $"O CHKDSK terminou com o código {FormatExitCode(exitCode)}: a unidade {drive} tem pendências que esta verificação não corrige. Num Terminal de administrador, chkdsk {drive} /f agenda a correção para a próxima reinicialização."
    };

    /// <summary>Códigos HRESULT (negativos como inteiro) saem em hexadecimal, como o Windows os documenta.</summary>
    private static string FormatExitCode(int exitCode) =>
        exitCode < 0 ? $"0x{exitCode:X8}" : exitCode.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Lê cada linha do processo: as que trazem porcentagem movem a barra, as demais viram a
    /// mensagem do momento. É thread-safe porque stdout e stderr chegam em threads diferentes.
    /// </summary>
    private sealed class ProgressTracker(IProgress<RepairProgressUpdate> progress)
    {
        // Cobre "23%", "[  45,2% ]" e "[==== 45.2% ]".
        private static readonly Regex PercentPattern = new(
            @"(?<!\d)(\d{1,3}(?:[.,]\d+)?)\s*%",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private const int SummaryMaxLength = 260;

        private readonly object _gate = new();
        private readonly StringBuilder _afterProgress = new();
        private double _lastPercent;
        private int _lastReported = -1;
        private bool _sawPercent;

        /// <summary>
        /// A primeira frase que a ferramenta escreveu depois da última linha de andamento: é o
        /// veredito dela. Nulo quando ela terminou sem informar andamento, porque aí o que há
        /// no começo da saída é o cabeçalho, não o resultado.
        /// </summary>
        public string? Summary
        {
            get
            {
                string text;
                lock (_gate)
                {
                    if (!_sawPercent) return null;
                    text = _afterProgress.ToString().Trim();
                }

                if (text.Length == 0) return null;
                var end = text.IndexOf(". ", StringComparison.Ordinal);
                var sentence = end < 0 ? text : text[..(end + 1)];
                return sentence.Length <= SummaryMaxLength ? sentence : sentence[..SummaryMaxLength].TrimEnd() + "…";
            }
        }

        public void Report(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;

            // O sfc.exe repinta a barra na mesma linha com \b.
            var text = line.Replace("\b", string.Empty).Replace("\r", string.Empty).Trim();
            if (text.Length == 0) return;

            // O CHKDSK escreve "Estágio: 32%; Total: 11%": o total é a última porcentagem da linha.
            var matches = PercentPattern.Matches(text);
            if (matches.Count > 0 &&
                double.TryParse(matches[^1].Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                int whole;
                lock (_gate)
                {
                    // A barra não volta: o DISM recomeça a contagem a cada fase.
                    _lastPercent = Math.Max(_lastPercent, Math.Clamp(value, 0, 100));
                    _sawPercent = true;
                    _afterProgress.Clear();

                    // O CHKDSK escreve várias linhas por segundo; a tela só precisa de um aviso por ponto percentual.
                    whole = (int)Math.Floor(_lastPercent);
                    if (whole == _lastReported) return;
                    _lastReported = whole;
                }

                progress.Report(new RepairProgressUpdate(DisplayCulture.Format($"{whole}%"), whole));
                return;
            }

            bool running;
            lock (_gate)
            {
                running = _sawPercent;
                if (running) _afterProgress.Append(text).Append(' ');
            }

            // Depois de 100% as linhas são o resultado, que a tela mostra quando o processo sai.
            if (!running) progress.Report(new RepairProgressUpdate(text, null));
        }
    }
}
