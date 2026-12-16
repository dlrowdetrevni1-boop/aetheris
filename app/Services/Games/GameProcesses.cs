using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DlrowOptimizer;

/// <summary>Como está a prioridade dos processos de um jogo.</summary>
public enum GamePriorityState
{
    /// <summary>O jogo não está aberto.</summary>
    NotRunning,

    /// <summary>Aberto, na prioridade normal ou abaixo dela.</summary>
    Normal,

    /// <summary>Aberto, com todos os processos acima do normal.</summary>
    Raised,

    /// <summary>Aberto, mas o Windows negou o acesso: é a proteção contra trapaça do jogo.</summary>
    Blocked
}

/// <summary>O estado relido depois de um pedido de mudança, e se o Windows negou algum processo.</summary>
public sealed record GamePriorityChange(GamePriorityState State, bool Refused);

/// <summary>
/// Reconhece os processos dos jogos do <see cref="GameCatalog"/> e lê ou muda a prioridade deles.
/// Cada leitura percorre a lista de processos do Windows uma vez só, para todos os jogos.
/// </summary>
public static class GameProcesses
{
    private const uint ProcessSetInformation = 0x0200;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint NormalPriorityClass = 0x00000020;
    private const uint HighPriorityClass = 0x00000080;
    private const uint RealtimePriorityClass = 0x00000100;
    private const uint AboveNormalPriorityClass = 0x00008000;
    private const uint StillActive = 259;
    private const uint Synchronize = 0x00100000;
    private const uint WaitObject0 = 0x00000000;
    private const uint WaitTimeout = 0x00000102;
    private const int ErrorInvalidParameter = 87;

    private static readonly string[] JavaHosts = ["javaw", "java"];

    private static readonly IReadOnlyList<Entry> Entries = BuildEntries();

    // javaw.exe pode ser qualquer programa em Java. A linha de comando, lida uma vez por processo,
    // é que diz se é o jogo. A chave junta o identificador com o início do processo, porque o
    // Windows reaproveita identificadores.
    private static readonly ConcurrentDictionary<(int Pid, long Start), string?> JavaGames = new();

    // Processos que o Windows não deixou acompanhar: cada um vai para o registro uma vez só,
    // e não a cada verificação do acompanhamento.
    private static readonly ConcurrentDictionary<int, byte> RefusedWatch = new();

    /// <summary>Para cada jogo da biblioteca que está aberto, os identificadores dos processos dele.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<int>> ReadLibrary()
    {
        var running = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (entry, pid) in Scan())
        {
            if (entry.LibraryId is null) continue;
            if (!running.TryGetValue(entry.LibraryId, out var pids)) running[entry.LibraryId] = pids = [];
            pids.Add(pid);
        }

        // Em ordem, para que a mesma lista de processos seja igual à da leitura anterior.
        return running.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<int>)pair.Value.Order().ToList(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// O primeiro jogo reconhecido que está aberto e que o Windows deixa acompanhar, com o nome que
    /// a tela mostra e o handle que segura o processo. Um jogo que não abre para isso não esconde
    /// os outros.
    /// </summary>
    public static (string Name, int Pid, SafeProcessHandle Handle)? OpenFirstWatched()
    {
        foreach (var (entry, pid) in Scan())
        {
            if (OpenToWatch(pid) is { } handle) return (entry.DisplayName, pid, handle);
        }

        return null;
    }

    /// <summary>Se o processo de um handle de <see cref="OpenFirstWatched"/> terminou; nulo quando o Windows não responde.</summary>
    public static bool? HasEnded(SafeProcessHandle handle)
    {
        var result = WaitForSingleObject(handle, 0);
        if (result == WaitTimeout) return false;
        if (result == WaitObject0) return true;
        AppLogger.Warning("O Windows não informou se o jogo acompanhado continua aberto", new { erro = Marshal.GetLastWin32Error() });
        return null;
    }

    /// <summary>
    /// Abre o processo só para saber quando ele termina, ou devolve nulo quando ele já terminou ou o
    /// Windows nega o acesso. Enquanto o handle está aberto, o Windows não dá o identificador dele a
    /// outro processo.
    /// </summary>
    private static SafeProcessHandle? OpenToWatch(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation | Synchronize, false, pid);
        if (handle.IsInvalid)
        {
            // Erro 87 quer dizer que o processo fechou entre a lista e a abertura.
            var error = Marshal.GetLastWin32Error();
            if (error != ErrorInvalidParameter && RefusedWatch.TryAdd(pid, 0))
                AppLogger.Warning("O Windows não deixou acompanhar um jogo aberto", new { processo = pid, erro = error });
            handle.Dispose();
            return null;
        }

        if (HasEnded(handle) == false) return handle;
        handle.Dispose();
        return null;
    }

    /// <summary>Lê a prioridade dos processos de um jogo aberto.</summary>
    public static GamePriorityState ReadPriority(IReadOnlyList<int> pids)
    {
        if (pids.Count == 0) return GamePriorityState.NotRunning;

        var readable = 0;
        var raised = 0;
        var denied = 0;
        foreach (var pid in pids)
        {
            using var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (handle.IsInvalid)
            {
                if (Marshal.GetLastWin32Error() == 5) denied++;
                continue;
            }

            // Um processo que já terminou continua abrindo enquanto alguém segura um handle dele.
            if (HasExited(handle)) continue;
            var priority = GetPriorityClass(handle);
            if (priority == 0) continue;
            readable++;
            if (priority is AboveNormalPriorityClass or HighPriorityClass or RealtimePriorityClass) raised++;
        }

        if (readable == 0) return denied > 0 ? GamePriorityState.Blocked : GamePriorityState.NotRunning;
        return raised == readable ? GamePriorityState.Raised : GamePriorityState.Normal;
    }

    /// <summary>
    /// Põe os processos do jogo acima do normal, ou de volta no normal, e devolve o estado relido.
    /// Nunca pede prioridade alta nem tempo real: acima disso o jogo disputa com o próprio Windows.
    /// </summary>
    public static GamePriorityChange SetPriority(IReadOnlyList<int> pids, bool raise)
    {
        var target = raise ? AboveNormalPriorityClass : NormalPriorityClass;
        var refused = false;
        foreach (var pid in pids)
        {
            using var handle = OpenProcess(ProcessSetInformation | ProcessQueryLimitedInformation, false, pid);
            if (handle.IsInvalid)
            {
                // Erro 5 é acesso negado. Qualquer outro quer dizer que o processo já fechou.
                if (Marshal.GetLastWin32Error() == 5) refused = true;
                continue;
            }

            if (HasExited(handle)) continue;

            // Um processo que o próprio jogo já deixou em prioridade alta não é rebaixado ao ligar.
            var current = GetPriorityClass(handle);
            if (raise && current is HighPriorityClass or RealtimePriorityClass) continue;
            if (SetPriorityClass(handle, target)) continue;

            refused = true;
            AppLogger.Warning("O Windows recusou a mudança de prioridade", new { processo = pid, erro = Marshal.GetLastWin32Error() });
        }

        return new GamePriorityChange(ReadPriority(pids), refused);
    }

    private static IEnumerable<(Entry Entry, int Pid)> Scan()
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            AppLogger.Warning("A lista de processos não foi lida", exception.Message);
            yield break;
        }

        var seenJava = new HashSet<(int, long)>();
        var finished = false;
        try
        {
            foreach (var process in processes)
            {
                string name;
                int pid;
                try
                {
                    name = process.ProcessName;
                    pid = process.Id;
                }
                catch (InvalidOperationException)
                {
                    continue;
                }

                if (JavaHosts.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    if (FindJavaGame(process, pid, seenJava) is { } javaEntry) yield return (javaEntry, pid);
                    continue;
                }

                foreach (var entry in Entries)
                {
                    if (entry.Matches(name)) yield return (entry, pid);
                }
            }

            finished = true;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();

            // Os processos Java que já fecharam saem da memória. Só vale para uma leitura que
            // chegou ao fim: quem para no primeiro jogo não viu os processos restantes.
            if (finished)
            {
                foreach (var key in JavaGames.Keys)
                {
                    if (!seenJava.Contains(key)) JavaGames.TryRemove(key, out _);
                }
            }
        }
    }

    private static Entry? FindJavaGame(Process process, int pid, HashSet<(int, long)> seen)
    {
        long start;
        try
        {
            start = process.StartTime.Ticks;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return null;
        }

        var key = (pid, start);
        seen.Add(key);
        if (!JavaGames.TryGetValue(key, out var libraryId))
        {
            // Sem a linha de comando não há decisão a guardar: a próxima leitura tenta de novo.
            if (ReadCommandLine(pid) is not { } commandLine) return null;
            libraryId = GameCatalog.Library.FirstOrDefault(game =>
                game.JavaCommandLineMarker is { } marker &&
                commandLine.Contains(marker, StringComparison.OrdinalIgnoreCase))?.Id;
            JavaGames[key] = libraryId;
        }

        return libraryId is null ? null : Entries.FirstOrDefault(entry => entry.LibraryId == libraryId);
    }

    private static string? ReadCommandLine(int pid)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {pid}");
            using var results = searcher.Get();
            foreach (var result in results)
            {
                using (result) return result["CommandLine"] as string;
            }
        }
        catch (Exception exception) when (exception is ManagementException or COMException or UnauthorizedAccessException)
        {
            AppLogger.Warning("A linha de comando de um processo Java não foi lida", exception.Message);
        }

        return null;
    }

    private static List<Entry> BuildEntries()
    {
        // De um jogo que roda em emulador só o emulador é visível: é esse o nome que o acompanhamento mostra.
        var entries = GameCatalog.Library
            .Select(game => new Entry(game.Id, game.RunsInEmulator ? "Emulador Android" : game.Name, game.ProcessNames))
            .ToList();
        entries.AddRange(GameCatalog.AlsoWatched.Select(game => new Entry(null, game.Name, game.ProcessNames)));
        return entries;
    }

    /// <summary>Os nomes de processo de um jogo: exatos, ou com um asterisco no meio.</summary>
    private sealed class Entry
    {
        private readonly HashSet<string> _exact = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string Prefix, string Suffix)> _patterns = [];

        public Entry(string? libraryId, string displayName, IEnumerable<string> processNames)
        {
            LibraryId = libraryId;
            DisplayName = displayName;
            foreach (var name in processNames)
            {
                var star = name.IndexOf('*');
                if (star < 0) _exact.Add(name);
                else _patterns.Add((name[..star], name[(star + 1)..]));
            }
        }

        public string? LibraryId { get; }

        public string DisplayName { get; }

        public bool Matches(string processName)
        {
            if (_exact.Contains(processName)) return true;
            foreach (var (prefix, suffix) in _patterns)
            {
                if (processName.Length >= prefix.Length + suffix.Length &&
                    processName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    processName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    private static bool HasExited(SafeProcessHandle handle) =>
        GetExitCodeProcess(handle, out var exitCode) && exitCode != StillActive;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetPriorityClass(SafeProcessHandle hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(SafeProcessHandle hProcess, uint dwPriorityClass);
}
