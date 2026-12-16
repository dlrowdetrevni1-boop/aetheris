using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static DlrowOptimizer.ProcessCreationNative;

namespace DlrowOptimizer;

/// <summary>O resultado de iniciar um programa a pedido de quem usa o Aetheris.</summary>
/// <param name="Failure">Quando o programa não começou, uma frase que diz por quê.</param>
public sealed record LaunchOutcome(bool Started, string? Failure = null);

/// <summary>
/// Inicia programas da pessoa (um jogo, o launcher de uma loja) sem os privilégios de
/// administrador com que o Aetheris roda.
///
/// Um processo criado pelo Aetheris herdaria a elevação dele: a Steam aberta assim iniciaria todos
/// os jogos como administrador. Para evitar isso o processo é criado como filho do Explorador de
/// Arquivos, que roda com o token normal da pessoa. É o atributo
/// <c>PROC_THREAD_ATTRIBUTE_PARENT_PROCESS</c> do CreateProcess, que só precisa do acesso
/// PROCESS_CREATE_PROCESS ao Explorador.
///
/// Quando o processo não pode ser criado como filho do Explorador (outra shell, sessão sem área
/// de trabalho, recusa do Windows), o programa não é iniciado: o resultado diz por quê. Só quando o
/// Aetheris não está elevado o programa é iniciado direto, porque não há elevação para herdar.
/// </summary>
public static class UnelevatedLauncher
{
    private const uint ProcessCreateProcess = 0x0080;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private static readonly IntPtr ParentProcessAttribute = 0x00020000;

    private static string ExplorerPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>Inicia um executável com os argumentos dados.</summary>
    public static LaunchOutcome Start(string fileName, string? arguments = null, string? workingDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var commandLine = string.IsNullOrWhiteSpace(arguments) ? $"\"{fileName}\"" : $"\"{fileName}\" {arguments}";
        var directory = workingDirectory ?? Path.GetDirectoryName(fileName);

        if (ProcessRunner.IsAdministrator())
            return StartAsShellChild(commandLine, directory);

        return StartDirect(new ProcessStartInfo(fileName, arguments ?? string.Empty)
        {
            UseShellExecute = false,
            WorkingDirectory = directory ?? string.Empty
        });
    }

    /// <summary>
    /// Abre um destino do shell: um endereço como <c>steam://</c>, um item de
    /// <c>shell:AppsFolder</c> ou um atalho. Quem abre é o Explorador, como num duplo clique.
    /// </summary>
    public static LaunchOutcome OpenShellTarget(string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);

        if (ProcessRunner.IsAdministrator())
            return StartAsShellChild($"\"{ExplorerPath}\" \"{target}\"", null);

        return StartDirect(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    /// <summary>Só para quando o Aetheris não está elevado: o programa herda o token normal da pessoa.</summary>
    private static LaunchOutcome StartDirect(ProcessStartInfo startInfo)
    {
        try
        {
            using var process = Process.Start(startInfo);
            return new LaunchOutcome(true);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            AppLogger.Warning("O Windows não iniciou o programa", new { destino = startInfo.FileName, erro = exception.Message });
            return new LaunchOutcome(false, exception.Message);
        }
    }

    private static LaunchOutcome StartAsShellChild(string commandLine, string? workingDirectory)
    {
        const string noShell = "O Explorador de Arquivos não está aberto para iniciar o programa sem os privilégios de administrador do Aetheris.";
        const string refused = "O Windows recusou criar o processo sem os privilégios de administrador do Aetheris.";

        var shellWindow = GetShellWindow();
        if (shellWindow == IntPtr.Zero) return NotStarted(noShell, "não há janela do Explorador de Arquivos", 0);
        GetWindowThreadProcessId(shellWindow, out var shellProcessId);
        if (shellProcessId == 0) return NotStarted(noShell, "a janela do Explorador de Arquivos não tem processo", 0);

        using var shell = OpenProcess(ProcessCreateProcess, false, shellProcessId);
        if (shell.IsInvalid)
            return NotStarted(refused, "o Explorador de Arquivos não pôde servir de pai do novo processo", Marshal.GetLastWin32Error());

        var attributes = IntPtr.Zero;
        var attributesInitialized = false;
        // O valor do atributo é um ponteiro para o handle, e precisa existir até a lista ser apagada.
        var parent = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            Marshal.WriteIntPtr(parent, shell.DangerousGetHandle());

            // A primeira chamada falha de propósito: ela só informa o tamanho da lista.
            var size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attributes = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size))
                return NotStarted(refused, "a lista de atributos do novo processo não foi criada", Marshal.GetLastWin32Error());
            attributesInitialized = true;

            if (!UpdateProcThreadAttribute(attributes, 0, ParentProcessAttribute, parent, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                return NotStarted(refused, "o Explorador de Arquivos não foi aceito como pai do novo processo", Marshal.GetLastWin32Error());

            var startup = new StartupInfoEx { lpAttributeList = attributes };
            startup.StartupInfo.cb = Marshal.SizeOf<StartupInfoEx>();

            // Com CREATE_NEW_CONSOLE um programa de console abre o próprio console, como num duplo
            // clique. Sem isso ele tentaria usar o console de quem o criou, que o processo pai não
            // tem, e encerraria ao iniciar. Um programa com janela ignora a opção.
            if (!CreateProcessW(null, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false, CreateNewConsole | ExtendedStartupInfoPresent,
                    IntPtr.Zero, string.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory, ref startup, out var information))
            {
                var error = Marshal.GetLastWin32Error();
                return NotStarted(error is ErrorFileNotFound or ErrorPathNotFound ? "O arquivo do programa não foi encontrado." : refused,
                    "o Windows não criou o processo como filho do Explorador de Arquivos", error);
            }

            CloseHandle(information.hThread);
            CloseHandle(information.hProcess);
            return new LaunchOutcome(true);
        }
        finally
        {
            if (attributesInitialized) DeleteProcThreadAttributeList(attributes);
            if (attributes != IntPtr.Zero) Marshal.FreeHGlobal(attributes);
            Marshal.FreeHGlobal(parent);
        }
    }

    // Com o Aetheris elevado não há início direto: o programa herdaria o token de administrador.
    private static LaunchOutcome NotStarted(string failure, string cause, int error)
    {
        AppLogger.Warning("O programa não foi iniciado sem os privilégios do Aetheris", new { causa = cause, erro = error });
        return new LaunchOutcome(false, failure);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int lpdwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);
}
