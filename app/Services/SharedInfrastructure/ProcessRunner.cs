using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace DlrowOptimizer;

/// <summary>
/// Resultado normalizado de um processo externo.
/// <see cref="Started"/> = false indica que o Windows não conseguiu nem iniciar o executável.
/// </summary>
public sealed record ProcessRunResult(bool Started, int ExitCode, string Output, string Error, bool TimedOut, string? Failure = null)
{
    /// <summary>Sucesso real: iniciou, não estourou o tempo e devolveu código 0.</summary>
    public bool Success => Started && !TimedOut && ExitCode == 0;

    /// <summary>stdout + stderr concatenados, para buscas por texto.</summary>
    public string Combined => string.IsNullOrEmpty(Error) ? Output : Output + Environment.NewLine + Error;

    /// <summary>Mensagem pronta para UI, em português.</summary>
    public string FriendlyMessage =>
        Failure is not null ? Failure :
        !Started ? "O Windows não iniciou o processo." :
        TimedOut ? "O comando excedeu o tempo limite e foi encerrado." :
        ExitCode != 0 ? $"O Windows retornou código {ExitCode}. {Error.Trim()} {Output.Trim()}".TrimEnd() :
        "Comando concluído pelo Windows.";

    internal static ProcessRunResult NotStarted(string failure) => new(false, -1, string.Empty, failure, false, failure);
    internal static ProcessRunResult Timeout(int timeoutMs) =>
        new(true, -1, string.Empty, $"O comando excedeu o limite de {timeoutMs} ms.", true, $"O comando excedeu o limite de {timeoutMs} ms e foi encerrado.");
}

/// <summary>
/// Ponto único de execução de processos externos (sc.exe, powercfg.exe, bcdedit.exe,
/// nvidia-smi.exe, wevtutil.exe, powershell.exe, sfc.exe, DISM.exe).
///
/// Substitui as implementações duplicadas <c>RunSc</c> (OptimizationController),
/// <c>RunSystemCommand</c>/<c>RunServiceCommand</c> (CustomizationController),
/// <c>RunCapture</c> (HardwareOptimizationService) e <c>Run</c>/<c>Capture</c>
/// (AdvancedHardwareService).
///
/// Correções de comportamento embutidas:
/// * o timeout é sempre efetivo — antes <c>ReadToEnd()</c> era chamado antes de
///   <c>WaitForExit(timeout)</c>, o que bloqueava indefinidamente e tornava o timeout inútil;
/// * ao estourar o tempo o processo e toda a árvore de filhos são encerrados
///   com <c>Kill(entireProcessTree: true)</c>, eliminando os deadlocks observados
///   em powercfg/DISM;
/// * stdout e stderr são lidos de forma assíncrona antes da espera, evitando o
///   deadlock clássico de buffer de pipe cheio.
/// </summary>
public static class ProcessRunner
{
    /// <summary>Tempo limite padrão para comandos curtos de consulta/ajuste.</summary>
    public const int DefaultTimeoutMs = 5000;

    // --------------------------------------------------------------- encoding

    private static Encoding? _consoleEncoding;

    /// <summary>
    /// Encoding do console OEM ativo no Windows (ex.: CP850 em português).
    /// Necessário para que as barras de progresso do SFC/DISM não quebrem os
    /// caracteres acentuados. Se o code page não estiver registrado no runtime,
    /// cai para UTF-8 sem lançar.
    /// </summary>
    public static Encoding ConsoleEncoding => _consoleEncoding ??= ResolveConsoleEncoding();

    private static Encoding ResolveConsoleEncoding()
    {
        try
        {
            // .NET does not register legacy OEM code pages by default. Register the
            // provider before resolving CP850/CP437 so localized console output keeps accents.
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var codePage = (int)GetOEMCP();
            if (codePage > 0) return Encoding.GetEncoding(codePage);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] ProcessRunner: code page OEM indisponível, usando UTF-8: {exception.Message}");
        }
        return Encoding.UTF8;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    // ------------------------------------------------------------ elevação

    /// <summary>Indica se o processo atual está elevado.</summary>
    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    /// <summary>
    /// Garante elevação, lançando <see cref="UnauthorizedAccessException"/> quando ausente.
    /// Substitui as cópias de <c>EnsureAdministrator()</c>/<c>IsAdministrator()</c>
    /// em OptimizationController e CustomizationController.
    /// </summary>
    public static void EnsureAdministrator()
    {
        if (!IsAdministrator())
            throw new UnauthorizedAccessException("Execute o Aetheris como Administrador para alterar configurações do sistema.");
    }

    // ------------------------------------------------------------ API async

    /// <summary>
    /// Executa um processo externo com timeout rigoroso.
    /// Quando <paramref name="elevated"/> é <c>true</c> a elevação é exigida antes de iniciar
    /// (nada é executado silenciosamente sem privilégio).
    /// </summary>
    public static Task<ProcessRunResult> RunCommandAsync(
        string fileName,
        string arguments,
        bool elevated = false,
        int timeoutMs = DefaultTimeoutMs,
        Encoding? encoding = null,
        CancellationToken cancellationToken = default) =>
        RunAsync(fileName, arguments, null, elevated, timeoutMs, encoding, null, cancellationToken);

    /// <summary>
    /// Sobrecarga com lista de argumentos — o Windows faz o escape, evitando erros de
    /// aspas em caminhos com espaço (era a origem de falhas em <c>bcdedit /set {current}</c>).
    /// </summary>
    public static Task<ProcessRunResult> RunCommandAsync(
        string fileName,
        IEnumerable<string> argumentList,
        bool elevated = false,
        int timeoutMs = DefaultTimeoutMs,
        Encoding? encoding = null,
        CancellationToken cancellationToken = default) =>
        RunAsync(fileName, null, argumentList, elevated, timeoutMs, encoding, null, cancellationToken);

    /// <summary>
    /// Executa um script PowerShell sem obfuscação, usando ArgumentList para que o
    /// runtime faça o escape do script como um único argumento. O script recebe
    /// ErrorActionPreference=Stop e não carrega perfil do usuário.
    /// </summary>
    public static Task<ProcessRunResult> RunPowerShellAsync(
        string script,
        bool elevated = false,
        int timeoutMs = 15000,
        CancellationToken cancellationToken = default)
    {
        return RunCommandAsync(
            "powershell.exe",
            new[] { "-NoProfile", "-NonInteractive", "-Command", "$ErrorActionPreference='Stop'; " + script },
            elevated,
            timeoutMs,
            Encoding.UTF8,
            cancellationToken);
    }

    /// <summary>
    /// Executa um processo externo transmitindo cada linha de stdout/stderr para
    /// <paramref name="onLine"/> assim que ela chega. Usado por SFC/DISM para as
    /// barras de progresso.
    /// </summary>
    public static Task<ProcessRunResult> RunStreamingAsync(
        string fileName,
        string arguments,
        Action<string> onLine,
        int timeoutMs = Timeout.Infinite,
        Encoding? encoding = null,
        CancellationToken cancellationToken = default) =>
        RunAsync(fileName, arguments, null, false, timeoutMs, encoding, onLine, cancellationToken);

    // ------------------------------------------------------------- API sync

    /// <summary>
    /// Versão síncrona para os caminhos que já rodam dentro de <c>Task.Run</c>.
    /// Não usa sync-over-async na espera: a leitura dos pipes é assíncrona e a espera
    /// usa <c>WaitForExit(timeout)</c>, então não há risco de deadlock.
    /// </summary>
    public static ProcessRunResult RunCommand(
        string fileName,
        string arguments,
        bool elevated = false,
        int timeoutMs = DefaultTimeoutMs,
        Encoding? encoding = null)
    {
        if (elevated && !IsAdministrator())
            return ProcessRunResult.NotStarted("Ação indisponível: o Aetheris precisa estar elevado como Administrador.");

        try
        {
            using var process = new Process { StartInfo = BuildStartInfo(fileName, arguments, null, encoding) };
            if (!process.Start()) return ProcessRunResult.NotStarted($"O Windows não iniciou {fileName}.");

            // Lê primeiro, espera depois: a ordem inversa (usada antes) travava o timeout.
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();

            if (timeoutMs != Timeout.Infinite && !process.WaitForExit(timeoutMs))
            {
                KillTree(process);
                return ProcessRunResult.Timeout(timeoutMs);
            }
            if (timeoutMs == Timeout.Infinite) process.WaitForExit();

            // Garante que os pipes foram drenados antes de ler os resultados.
            try { Task.WaitAll(new Task[] { outputTask, errorTask }, 2000); }
            catch (Exception exception) { Trace.WriteLine($"[dlrow] ProcessRunner: stdout/stderr não drenados completamente: {exception.Message}"); }
            return new ProcessRunResult(true, process.ExitCode, Safe(outputTask), Safe(errorTask), false);
        }
        catch (Win32Exception)
        {
            return ProcessRunResult.NotStarted($"{fileName} indisponível neste Windows ou sem permissão de administrador.");
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] ProcessRunner.RunCommand falhou em {fileName} {arguments}: {exception}");
            return ProcessRunResult.NotStarted("Não foi possível executar a operação do Windows.");
        }
    }

    /// <summary>Versão síncrona de <see cref="RunPowerShellAsync"/>.</summary>
    public static ProcessRunResult RunPowerShell(string script, bool elevated = false, int timeoutMs = 15000)
    {
        if (elevated && !IsAdministrator())
            return ProcessRunResult.NotStarted("Ação indisponível: o Aetheris precisa estar elevado como Administrador.");

        try
        {
            using var process = new Process
            {
                StartInfo = BuildStartInfo(
                    "powershell.exe",
                    null,
                    new[] { "-NoProfile", "-NonInteractive", "-Command", "$ErrorActionPreference='Stop'; " + script },
                    Encoding.UTF8)
            };
            if (!process.Start()) return ProcessRunResult.NotStarted("O Windows não iniciou o PowerShell.");
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (timeoutMs != Timeout.Infinite && !process.WaitForExit(timeoutMs))
            {
                KillTree(process);
                return ProcessRunResult.Timeout(timeoutMs);
            }
            if (timeoutMs == Timeout.Infinite) process.WaitForExit();
            try { Task.WaitAll(new Task[] { outputTask, errorTask }, 2000); } catch { }
            return new ProcessRunResult(true, process.ExitCode, Safe(outputTask), Safe(errorTask), false);
        }
        catch (Win32Exception)
        {
            return ProcessRunResult.NotStarted("O PowerShell não está disponível neste Windows ou não possui permissão suficiente.");
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] ProcessRunner.RunPowerShell falhou: {exception}");
            return ProcessRunResult.NotStarted("Não foi possível executar a operação do Windows.");
        }
    }

    /// <summary>
    /// Atalho de consulta: devolve stdout+stderr e string vazia em qualquer falha.
    /// Substitui os antigos <c>Capture</c>/<c>RunCapture</c> usados só para procurar texto.
    /// </summary>
    public static string Capture(string fileName, string arguments, int timeoutMs = 3000)
    {
        var result = RunCommand(fileName, arguments, elevated: false, timeoutMs);
        return result.Started ? result.Combined : string.Empty;
    }

    // --------------------------------------------------------------- interno

    private static async Task<ProcessRunResult> RunAsync(
        string fileName,
        string? arguments,
        IEnumerable<string>? argumentList,
        bool elevated,
        int timeoutMs,
        Encoding? encoding,
        Action<string>? onLine,
        CancellationToken cancellationToken)
    {
        if (elevated && !IsAdministrator())
            return ProcessRunResult.NotStarted("Ação indisponível: o Aetheris precisa estar elevado como Administrador.");

        Process? process = null;
        try
        {
            process = new Process { StartInfo = BuildStartInfo(fileName, arguments, argumentList, encoding), EnableRaisingEvents = true };

            var output = new StringBuilder();
            var error = new StringBuilder();

            if (onLine is not null)
            {
                process.OutputDataReceived += (_, e) => Append(output, e.Data, onLine);
                process.ErrorDataReceived += (_, e) => Append(error, e.Data, onLine);
            }

            if (!process.Start()) return ProcessRunResult.NotStarted($"O Windows não iniciou {fileName}.");

            Task<string>? outputTask = null;
            Task<string>? errorTask = null;
            if (onLine is not null)
            {
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            else
            {
                outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            }

            using var timeoutSource = timeoutMs == Timeout.Infinite
                ? new CancellationTokenSource()
                : new CancellationTokenSource(timeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutSource.Token, cancellationToken);

            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                KillTree(process);
                if (cancellationToken.IsCancellationRequested)
                    return new ProcessRunResult(true, -1, output.ToString(), error.ToString(), false, "A operação foi cancelada e o processo foi encerrado.");
                return ProcessRunResult.Timeout(timeoutMs);
            }

            if (onLine is not null)
            {
                // WaitForExit() sem argumento garante que os handlers assíncronos terminaram.
                process.WaitForExit();
                return new ProcessRunResult(true, process.ExitCode, output.ToString(), error.ToString(), false);
            }

            var stdout = outputTask is null ? string.Empty : await SafeAsync(outputTask).ConfigureAwait(false);
            var stderr = errorTask is null ? string.Empty : await SafeAsync(errorTask).ConfigureAwait(false);
            return new ProcessRunResult(true, process.ExitCode, stdout, stderr, false);
        }
        catch (Win32Exception)
        {
            return ProcessRunResult.NotStarted($"{fileName} indisponível neste Windows ou sem permissão de administrador.");
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] ProcessRunner.RunAsync falhou em {fileName}: {exception}");
            return ProcessRunResult.NotStarted("Não foi possível executar a operação do Windows.");
        }
        finally { process?.Dispose(); }
    }

    private static ProcessStartInfo BuildStartInfo(string fileName, string? arguments, IEnumerable<string>? argumentList, Encoding? encoding)
    {
        var info = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding ?? ConsoleEncoding,
            StandardErrorEncoding = encoding ?? ConsoleEncoding
        };
        if (arguments is not null) info.Arguments = arguments;
        if (argumentList is not null) foreach (var argument in argumentList) info.ArgumentList.Add(argument);
        return info;
    }

    private static void Append(StringBuilder buffer, string? line, Action<string> onLine)
    {
        if (line is null) return;
        lock (buffer) buffer.AppendLine(line);
        try { onLine(line); } catch (Exception exception) { Trace.WriteLine($"[dlrow] ProcessRunner: handler de linha falhou: {exception.Message}"); }
    }

    private static void KillTree(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception exception) { Trace.WriteLine($"[dlrow] ProcessRunner: Kill(true) falhou: {exception.Message}"); }
        try { process.WaitForExit(2000); }
        catch (Exception exception) { Trace.WriteLine($"[dlrow] ProcessRunner: espera pós-encerramento falhou: {exception.Message}"); }
    }

    private static string Safe(Task<string> task)
    {
        try { return task.IsCompletedSuccessfully ? task.Result : string.Empty; }
        catch { return string.Empty; }
    }

    private static async Task<string> SafeAsync(Task<string> task)
    {
        try { return await task.ConfigureAwait(false); }
        catch { return string.Empty; }
    }
}
