using System.Globalization;
using System.IO;
using System.Text;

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
/// * SFC, DISM e CHKDSK rodam ligados a um pseudoconsole, porque o <c>sfc.exe</c> só informa a
///   porcentagem quando escreve num console. Onde o pseudoconsole não existe (antes do
///   Windows 10 1809) a saída é lida por pipe: aí o <c>sfc.exe</c> escreve em UTF-16LE, e o
///   DISM e o CHKDSK no code page OEM do console;
/// * as ferramentas são chamadas pelo caminho completo em System32, e não pelo nome;
/// * o <see cref="CancellationToken"/> encerra o processo e os filhos dele;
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

    /// <param name="encoding">Como a ferramenta codifica a saída quando lida por pipe.</param>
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
        var tracker = new RepairProgressTracker(progress);
        var path = Path.Combine(Environment.SystemDirectory, fileName);

        var reading = "pseudoconsole";
        var result = await PseudoConsoleRunner.RunAsync(path, arguments, tracker.ReportScreen, cancellationToken).ConfigureAwait(false);
        if (result is null)
        {
            reading = "pipe";
            result = await ProcessRunner.RunStreamingAsync(
                path,
                arguments,
                tracker.ReportLine,
                timeoutMs: Timeout.Infinite,
                encoding: encoding,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        // O que a ferramenta escreveu fica no registro: é o que explica uma verificação que
        // terminou, ou foi cancelada, sem ter informado andamento.
        AppLogger.Info($"{label} encerrado", new
        {
            leitura = reading,
            iniciou = result.Started,
            codigo = result.ExitCode,
            cancelado = cancellationToken.IsCancellationRequested,
            saida = Tail(result.Combined)
        });

        if (!result.Started)
            return new RepairResult(false, -1, $"O Windows não iniciou o {label}.");
        if (cancellationToken.IsCancellationRequested)
            return new RepairResult(false, -1, $"{label} cancelado antes de terminar.");

        return new RepairResult(result.ExitCode == 0, result.ExitCode, describe(label, result.ExitCode, tracker.Summary));
    }

    /// <summary>O fim da saída de uma ferramenta, no tamanho que cabe numa linha do registro.</summary>
    private static string Tail(string text)
    {
        const int limit = 1500;
        var trimmed = text.Trim();
        return trimmed.Length <= limit ? trimmed : trimmed[^limit..];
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
}
