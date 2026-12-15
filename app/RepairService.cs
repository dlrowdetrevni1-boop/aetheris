using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DlrowOptimizer;

public sealed record RepairProgressUpdate(string Message, double Percent);
public sealed record RepairResult(bool Success, int ExitCode, string Message);

/// <summary>
/// Execução de SFC e DISM com progresso em tempo real.
///
/// Correções desta refatoração:
/// * removido o <c>Task.Run</c> redundante que envolvia um método já assíncrono
///   (dobrava o agendamento no thread pool sem ganho algum);
/// * <see cref="CancellationToken"/> em toda a cadeia — cancelar a UI agora encerra
///   sfc.exe/DISM.exe e toda a árvore de processos filhos via ProcessRunner;
/// * encoding correto: o <c>sfc.exe</c> escreve em UTF-16LE e o <c>DISM.exe</c> no
///   code page OEM do console. Antes tudo era lido como UTF-8, o que quebrava os
///   acentos e a barra de progresso ("Verificação" virava lixo binário).
/// </summary>
public sealed class RepairService
{
    private const string SfcExecutable = "sfc.exe";
    private const string DismExecutable = "DISM.exe";

    /// <summary>Executa <c>sfc /scannow</c>. Sem timeout: a varredura pode levar 20+ minutos.</summary>
    public Task<RepairResult> RunSfcAsync(IProgress<RepairProgressUpdate> progress, CancellationToken cancellationToken = default) =>
        RunAsync(SfcExecutable, "/scannow", progress, "SFC", Encoding.Unicode, cancellationToken);

    /// <summary>Executa <c>DISM /Online /Cleanup-Image /RestoreHealth</c>.</summary>
    public Task<RepairResult> RunDismAsync(IProgress<RepairProgressUpdate> progress, CancellationToken cancellationToken = default) =>
        RunAsync(DismExecutable, "/Online /Cleanup-Image /RestoreHealth", progress, "DISM", ProcessRunner.ConsoleEncoding, cancellationToken);

    private static async Task<RepairResult> RunAsync(
        string fileName,
        string arguments,
        IProgress<RepairProgressUpdate> progress,
        string label,
        Encoding encoding,
        CancellationToken cancellationToken)
    {
        if (!ProcessRunner.IsAdministrator())
            return new RepairResult(false, -1, $"{label} exige privilégios de Administrador. Reabra o Aetheris como Administrador.");

        progress.Report(new RepairProgressUpdate($"{label}: iniciando verificação...", 1));

        var tracker = new ProgressTracker(label, progress);

        var result = await ProcessRunner.RunStreamingAsync(
            fileName,
            arguments,
            tracker.Report,
            timeoutMs: Timeout.Infinite,
            encoding: encoding,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!result.Started)
            return new RepairResult(false, -1, $"O Windows não iniciou o {label}: {result.FriendlyMessage}");

        if (cancellationToken.IsCancellationRequested)
        {
            progress.Report(new RepairProgressUpdate($"{label}: cancelado pelo usuário.", tracker.LastPercent));
            return new RepairResult(false, -1, $"{label} foi cancelado e o processo encerrado.");
        }

        var success = result.ExitCode == 0;
        progress.Report(new RepairProgressUpdate(success ? $"{label}: concluído · 100%" : $"{label}: finalizado com código {result.ExitCode}", 100));
        return new RepairResult(success, result.ExitCode, BuildResult(label, success, result.Combined, result.ExitCode));
    }

    /// <summary>
    /// Traduz cada linha do processo em progresso monotônico. É thread-safe porque
    /// stdout e stderr chegam em threads distintas do pool.
    /// </summary>
    private sealed class ProgressTracker
    {
        // Cobre "23%", "[  45,2% ]" e "[==== 45.2% ]".
        private static readonly Regex PercentPattern = new(
            @"(?<!\d)(\d{1,3}(?:[.,]\d+)?)\s*%",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly string _label;
        private readonly IProgress<RepairProgressUpdate> _progress;
        private readonly object _gate = new();
        private double _lastPercent;

        public ProgressTracker(string label, IProgress<RepairProgressUpdate> progress)
        {
            _label = label;
            _progress = progress;
        }

        public double LastPercent { get { lock (_gate) return _lastPercent; } }

        public void Report(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;

            // O sfc.exe repinta a barra na mesma linha com \b — limpa antes de exibir.
            var text = line.Replace("\b", string.Empty).Replace("\r", string.Empty).Trim();
            if (text.Length == 0) return;

            var match = PercentPattern.Match(text);
            if (match.Success &&
                double.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                double percent;
                lock (_gate)
                {
                    // Nunca deixa a barra retroceder: o DISM reinicia a contagem entre fases.
                    var candidate = Math.Clamp(value, 0, 99);
                    if (candidate >= _lastPercent) _lastPercent = candidate;
                    percent = _lastPercent;
                }
                _progress.Report(new RepairProgressUpdate($"{_label}: {percent:0}%", percent));
                return;
            }

            _progress.Report(new RepairProgressUpdate($"{_label}: {text}", LastPercent));
        }
    }

    private static string BuildResult(string label, bool success, string output, int exitCode)
    {
        if (!success)
            return $"{label} terminou com erro (código {exitCode}). Verifique se o aplicativo está elevado e consulte CBS.log em %WINDIR%\\Logs\\CBS.";

        if (Contains(output, "no integrity violations", "não encontrou violações", "nao encontrou violacoes"))
            return "Nenhuma violação de integridade encontrada.";

        if (Contains(output, "successfully repaired", "reparados com sucesso", "operation completed successfully", "operação foi concluída com êxito"))
            return "Arquivos corrompidos reparados com sucesso.";

        if (Contains(output, "unable to fix", "não foi possível corrigir"))
            return $"{label} encontrou problemas que não pôde corrigir. Execute o DISM e repita o SFC.";

        return $"{label} concluído com sucesso pelo Windows.";
    }

    private static bool Contains(string haystack, params string[] needles) =>
        needles.Any(needle => haystack.Contains(needle, StringComparison.OrdinalIgnoreCase));
}
