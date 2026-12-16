using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DlrowOptimizer;

/// <summary>
/// Executa um programa de console ligado a um pseudoconsole do Windows (ConPTY) e entrega, a
/// cada mudança, as linhas como apareceriam na janela do console.
///
/// Existe porque o <c>sfc.exe</c> só informa o andamento quando escreve num console: lido por
/// um pipe comum ele não entrega nenhum byte enquanto verifica (medido no build 26100), e a
/// porcentagem nunca chega à tela. Com o pseudoconsole o programa se comporta como numa
/// janela de console, e a saída vem em UTF-8 qualquer que seja o code page da ferramenta.
///
/// O pseudoconsole existe a partir do Windows 10 1809. Antes disso, ou quando o Windows recusa
/// a criação, <see cref="RunAsync"/> devolve nulo e o chamador lê a saída pelo pipe.
///
/// Segue o contrato documentado em "Creating a Pseudoconsole session" e "ClosePseudoConsole":
/// as pontas do pipe entregues ao pseudoconsole são fechadas aqui depois do CreateProcess, a
/// saída é lida numa thread própria e continua sendo lida até o pseudoconsole fechar o pipe.
/// </summary>
public static class PseudoConsoleRunner
{
    // Larga para que nenhuma frase das ferramentas quebre no meio de uma palavra, e alta para
    // que a saída do SFC e do DISM caiba inteira sem rolar.
    private const short Columns = 200;
    private const short Rows = 60;

    private const int PseudoConsoleBuild = 17763;

    // Depois que o processo sai, o console ainda pode estar entregando o último quadro.
    private const int QuietAfterExitMs = 200;
    private const int QuietAfterExitLimitMs = 1500;
    private const int DrainLimitMs = 5000;

    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const int StartfUseStdHandles = 0x00000100;
    private static readonly IntPtr PseudoConsoleAttribute = 0x00020016;

    private const string CancelledMessage = "A operação foi cancelada e o processo foi encerrado.";

    /// <summary>Indica se este Windows tem pseudoconsole (Windows 10 1809 ou mais novo).</summary>
    public static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, PseudoConsoleBuild);

    /// <summary>
    /// Executa <paramref name="fileName"/> até o fim. <paramref name="onScreen"/> recebe as linhas
    /// da tela a cada trecho de saída, numa thread de leitura. O cancelamento encerra o processo
    /// e os filhos dele.
    /// </summary>
    /// <param name="onRawOutput">Diagnóstico: o fluxo como o console o entregou, antes de virar tela.</param>
    /// <returns>Nulo quando o pseudoconsole não pôde ser criado; o chamador deve usar o pipe.</returns>
    public static async Task<ProcessRunResult?> RunAsync(
        string fileName,
        string arguments,
        Action<IReadOnlyList<string>> onScreen,
        CancellationToken cancellationToken = default,
        Action<string>? onRawOutput = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(onScreen);

        if (!IsSupported) return null;

        Session session;
        try
        {
            var started = Session.Start(fileName, arguments);
            if (started.Session is null) return started.Failure;
            session = started.Session;
        }
        catch (Exception exception) when (exception is EntryPointNotFoundException or DllNotFoundException)
        {
            Trace.WriteLine($"[dlrow] PseudoConsoleRunner: API de pseudoconsole ausente: {exception.Message}");
            return null;
        }

        using (session)
        {
            return await session.RunToEndAsync(onScreen, onRawOutput, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Um processo ligado ao seu pseudoconsole, com os handles que a sessão mantém abertos.</summary>
    private sealed class Session : IDisposable
    {
        private readonly object _screenGate = new();
        private readonly TerminalScreen _screen;
        private readonly FileStream _input;
        private readonly SafeFileHandle _outputRead;
        private readonly ProcessWaitHandle _process;
        private readonly int _processId;
        private IntPtr _console;
        private long _lastOutputTick = Environment.TickCount64;

        private Session(IntPtr console, SafeFileHandle inputWrite, SafeFileHandle outputRead, ProcessWaitHandle process, int processId)
        {
            _console = console;
            _input = new FileStream(inputWrite, FileAccess.Write, bufferSize: 0, isAsync: false);
            _outputRead = outputRead;
            _process = process;
            _processId = processId;
            _screen = new TerminalScreen(Columns, Rows) { Reply = SendReply };
        }

        /// <summary>
        /// Cria os pipes, o pseudoconsole e o processo. Devolve as duas partes nulas quando o
        /// pseudoconsole não pôde ser criado, e só a falha quando foi o processo que não iniciou.
        /// </summary>
        public static (Session? Session, ProcessRunResult? Failure) Start(string fileName, string arguments)
        {
            SafeFileHandle? inputRead = null, inputWrite = null, outputRead = null, outputWrite = null;
            var console = IntPtr.Zero;
            var attributes = IntPtr.Zero;
            var attributesInitialized = false;
            var owned = false;

            try
            {
                if (!CreatePipe(out inputRead, out inputWrite, IntPtr.Zero, 0) ||
                    !CreatePipe(out outputRead, out outputWrite, IntPtr.Zero, 0))
                {
                    Trace.WriteLine($"[dlrow] PseudoConsoleRunner: CreatePipe falhou com o erro {Marshal.GetLastWin32Error()}.");
                    return (null, null);
                }

                var created = CreatePseudoConsole(new Coord { X = Columns, Y = Rows }, inputRead, outputWrite, 0, out console);
                if (created != 0)
                {
                    Trace.WriteLine($"[dlrow] PseudoConsoleRunner: CreatePseudoConsole devolveu 0x{created:X8}.");
                    console = IntPtr.Zero;
                    return (null, null);
                }

                // A primeira chamada falha de propósito: ela só informa o tamanho da lista.
                var size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                attributes = Marshal.AllocHGlobal(size);
                if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size))
                {
                    Trace.WriteLine($"[dlrow] PseudoConsoleRunner: a lista de atributos não foi criada (erro {Marshal.GetLastWin32Error()}).");
                    return (null, null);
                }

                attributesInitialized = true;

                // O valor do atributo é o próprio handle do pseudoconsole, não um ponteiro para ele.
                if (!UpdateProcThreadAttribute(attributes, 0, PseudoConsoleAttribute, console, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                {
                    Trace.WriteLine($"[dlrow] PseudoConsoleRunner: o atributo de pseudoconsole foi recusado (erro {Marshal.GetLastWin32Error()}).");
                    return (null, null);
                }

                // STARTF_USESTDHANDLES com os três handles nulos: sem isso, um Aetheris aberto com a
                // saída redirecionada passaria esses handles ao filho, que escreveria neles e não
                // no pseudoconsole. É o que o Windows Terminal faz ao criar os processos dele.
                var startup = new StartupInfoEx { lpAttributeList = attributes };
                startup.StartupInfo.cb = Marshal.SizeOf<StartupInfoEx>();
                startup.StartupInfo.dwFlags = StartfUseStdHandles;

                var commandLine = new StringBuilder(string.IsNullOrEmpty(arguments) ? $"\"{fileName}\"" : $"\"{fileName}\" {arguments}");
                if (!CreateProcessW(null, commandLine, IntPtr.Zero, IntPtr.Zero, false, ExtendedStartupInfoPresent, IntPtr.Zero, null, ref startup, out var information))
                {
                    var error = Marshal.GetLastWin32Error();
                    Trace.WriteLine($"[dlrow] PseudoConsoleRunner: CreateProcess falhou em {fileName} com o erro {error}.");
                    return (null, ProcessRunResult.NotStarted($"{Path.GetFileName(fileName)} indisponível neste Windows ou sem permissão de administrador."));
                }

                CloseHandle(information.hThread);
                var session = new Session(console, inputWrite, outputRead, new ProcessWaitHandle(information.hProcess), information.dwProcessId);
                owned = true;
                return (session, null);
            }
            finally
            {
                if (attributesInitialized) DeleteProcThreadAttributeList(attributes);
                if (attributes != IntPtr.Zero) Marshal.FreeHGlobal(attributes);

                // As pontas entregues ao pseudoconsole: com elas fechadas aqui, a leitura percebe
                // o fim quando o pseudoconsole fecha as cópias dele.
                inputRead?.Dispose();
                outputWrite?.Dispose();

                if (!owned)
                {
                    inputWrite?.Dispose();
                    outputRead?.Dispose();
                    if (console != IntPtr.Zero) ClosePseudoConsole(console);
                }
            }
        }

        public async Task<ProcessRunResult> RunToEndAsync(
            Action<IReadOnlyList<string>> onScreen,
            Action<string>? onRawOutput,
            CancellationToken cancellationToken)
        {
            var reader = Task.Factory.StartNew(
                () => ReadOutput(onScreen, onRawOutput),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);

            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var wait = ThreadPool.RegisterWaitForSingleObject(
                _process,
                static (state, _) => ((TaskCompletionSource)state!).TrySetResult(),
                exited,
                Timeout.Infinite,
                executeOnlyOnce: true);

            try
            {
                using (cancellationToken.Register(KillTree))
                {
                    await exited.Task.ConfigureAwait(false);
                }
            }
            finally
            {
                wait.Unregister(null);
            }

            var exitCode = GetExitCodeProcess(_process.SafeWaitHandle, out var code) ? unchecked((int)code) : -1;

            await WaitForQuietOutputAsync().ConfigureAwait(false);

            // Fora da thread de leitura: nas versões anteriores ao Windows 11 24H2 esta chamada só
            // volta quando o console termina, e ele só termina com a saída sendo lida até o fim.
            await Task.Run(ClosePseudoConsoleOnce).ConfigureAwait(false);

            if (await Task.WhenAny(reader, Task.Delay(DrainLimitMs)).ConfigureAwait(false) != reader)
            {
                Trace.WriteLine("[dlrow] PseudoConsoleRunner: o console não fechou a saída a tempo; a leitura foi interrompida.");
                CancelIoEx(_outputRead, IntPtr.Zero);
                await Task.WhenAny(reader, Task.Delay(DrainLimitMs)).ConfigureAwait(false);
            }

            string output;
            lock (_screenGate) output = string.Join(Environment.NewLine, _screen.Lines());

            return cancellationToken.IsCancellationRequested
                ? new ProcessRunResult(true, -1, output, string.Empty, false, CancelledMessage)
                : new ProcessRunResult(true, exitCode, output, string.Empty, false);
        }

        public void Dispose()
        {
            // A ordem importa: o pipe de saída fecha antes do pseudoconsole, como a documentação
            // pede para quem não vai mais ler.
            _outputRead.Dispose();
            ClosePseudoConsoleOnce();
            _input.Dispose();
            _process.Dispose();
        }

        private void ReadOutput(Action<IReadOnlyList<string>> onScreen, Action<string>? onRawOutput)
        {
            var decoder = Encoding.UTF8.GetDecoder();
            var bytes = new byte[4096];
            var characters = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];

            try
            {
                using var stream = new FileStream(_outputRead, FileAccess.Read, bufferSize: 0, isAsync: false);
                while (true)
                {
                    var read = stream.Read(bytes, 0, bytes.Length);
                    if (read <= 0) break;

                    var count = decoder.GetChars(bytes, 0, read, characters, 0);
                    Volatile.Write(ref _lastOutputTick, Environment.TickCount64);

                    IReadOnlyList<string> lines;
                    lock (_screenGate)
                    {
                        _screen.Write(characters.AsSpan(0, count));
                        lines = _screen.Lines();
                    }

                    try
                    {
                        onRawOutput?.Invoke(new string(characters, 0, count));
                        onScreen(lines);
                    }
                    catch (Exception exception)
                    {
                        Trace.WriteLine($"[dlrow] PseudoConsoleRunner: o tratador da tela falhou: {exception.Message}");
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // O pseudoconsole fechou o pipe, ou a leitura foi interrompida no encerramento.
            }
        }

        /// <summary>Espera a saída ficar parada por um instante, com um limite, antes de fechar o console.</summary>
        private async Task WaitForQuietOutputAsync()
        {
            var limit = Environment.TickCount64 + QuietAfterExitLimitMs;
            while (Environment.TickCount64 < limit &&
                   Environment.TickCount64 - Volatile.Read(ref _lastOutputTick) < QuietAfterExitMs)
            {
                await Task.Delay(50).ConfigureAwait(false);
            }
        }

        private void ClosePseudoConsoleOnce()
        {
            var console = Interlocked.Exchange(ref _console, IntPtr.Zero);
            if (console != IntPtr.Zero) ClosePseudoConsole(console);
        }

        private void KillTree()
        {
            try
            {
                using var process = Process.GetProcessById(_processId);
                process.Kill(entireProcessTree: true);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // ArgumentException: o processo já tinha saído.
                Trace.WriteLine($"[dlrow] PseudoConsoleRunner: encerrar o processo {_processId} falhou: {exception.Message}");
            }
        }

        /// <summary>Resposta a um pedido de estado do console, escrita na entrada do pseudoconsole.</summary>
        private void SendReply(string text)
        {
            try
            {
                _input.Write(Encoding.UTF8.GetBytes(text));
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or NotSupportedException)
            {
                Trace.WriteLine($"[dlrow] PseudoConsoleRunner: a resposta ao console não foi enviada: {exception.Message}");
            }
        }
    }

    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(IntPtr handle) => SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: true);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Coord
    {
        public short X;
        public short Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe, IntPtr lpPipeAttributes, int nSize);

    [DllImport("kernel32.dll")]
    private static extern int CreatePseudoConsole(Coord size, SafeFileHandle hInput, SafeFileHandle hOutput, uint dwFlags, out IntPtr phPC);

    [DllImport("kernel32.dll")]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfoEx lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeWaitHandle hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle hFile, IntPtr lpOverlapped);
}
