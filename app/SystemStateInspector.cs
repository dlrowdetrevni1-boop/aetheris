using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace DlrowOptimizer;

public enum OptimizationItem
{
    Telemetry,
    Mmcss,
    NetworkThrottling,
    PowerThrottling,
    Hibernation,
    SysMain,
    MemoryCompression,
    PrintSpooler,
    WindowsSearch
}

public sealed record OptimizationState(bool IsOptimized, bool IsAvailable, string Detail)
{
    public string Tag => !IsAvailable ? "Não disponível" : IsOptimized ? "Já ativado no SO" : "Não aplicado";
}

public sealed record GameModeState(bool HagsEnabled, bool DvrDisabled, bool FsoConfigured);

public sealed class SystemStateSnapshot
{
    public DateTime CapturedAt { get; init; } = DateTime.Now;
    public IReadOnlyDictionary<OptimizationItem, OptimizationState> Items { get; init; } = new Dictionary<OptimizationItem, OptimizationState>();

    public OptimizationState this[OptimizationItem item] => Items.TryGetValue(item, out var state)
        ? state
        : new OptimizationState(false, false, "Estado indisponível");
}

public sealed class SystemStateInspector
{
    private const string MultimediaProfile = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";

    public Task<SystemStateSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(Read, cancellationToken);
    }

    public GameModeState ReadGameModeState()
    {
        var hags = ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode");
        var dvr = ReadDword(Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled");
        var fso = ReadDword(Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_FSEBehaviorMode");
        return new GameModeState(hags == 2, dvr == 0, fso == 2);
    }

    public SystemStateSnapshot Read()
    {
        var items = new Dictionary<OptimizationItem, OptimizationState>
        {
            [OptimizationItem.Telemetry] = ReadTelemetry(),
            [OptimizationItem.Mmcss] = ReadMmcss(),
            [OptimizationItem.NetworkThrottling] = ReadNetworkThrottling(),
            [OptimizationItem.PowerThrottling] = ReadPowerThrottling(),
            [OptimizationItem.Hibernation] = ReadHibernation(),
            [OptimizationItem.SysMain] = ReadServiceOptimization("SysMain", "SysMain / Superfetch"),
            [OptimizationItem.MemoryCompression] = ReadMemoryCompression(),
            [OptimizationItem.PrintSpooler] = ReadServiceOptimization("Spooler", "Spooler de Impressão"),
            [OptimizationItem.WindowsSearch] = ReadServiceOptimization("WSearch", "Windows Search")
        };
        return new SystemStateSnapshot { CapturedAt = DateTime.Now, Items = items };
    }

    private static OptimizationState ReadTelemetry()
    {
        var diagTrack = ReadServiceDisabledAndStopped("DiagTrack");
        var push = ReadServiceDisabledAndStopped("dmwappushservice");
        var available = diagTrack.Available || push.Available;
        var optimized = diagTrack.Optimized && push.Optimized;
        return new OptimizationState(optimized, available, optimized
            ? "DiagTrack e dmwappushservice estão desativados."
            : "Requer os serviços DiagTrack e dmwappushservice desativados.");
    }

    private static OptimizationState ReadMmcss()
    {
        var value = ReadDword(Registry.LocalMachine, MultimediaProfile, "SystemResponsiveness");
        return new OptimizationState(value == 0, value.HasValue, value == 0 ? "SystemResponsiveness = 0" : "SystemResponsiveness diferente de 0");
    }

    private static OptimizationState ReadNetworkThrottling()
    {
        var value = ReadDword(Registry.LocalMachine, MultimediaProfile, "NetworkThrottlingIndex");
        return new OptimizationState(value == uint.MaxValue, value.HasValue, value == uint.MaxValue ? "NetworkThrottlingIndex = ffffffff" : "Índice de throttling diferente de ffffffff");
    }

    private static OptimizationState ReadPowerThrottling()
    {
        const string path = @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling";
        var value = ReadDword(Registry.LocalMachine, path, "PowerThrottlingOff");
        return new OptimizationState(value == 1, value.HasValue, value == 1 ? "PowerThrottlingOff = 1" : "PowerThrottlingOff não está em 1");
    }

    private static OptimizationState ReadHibernation()
    {
        try
        {
            var systemDrive = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
            var hiberFile = Path.Combine(systemDrive + Path.DirectorySeparatorChar, "hiberfil.sys");
            var available = Directory.Exists(systemDrive + Path.DirectorySeparatorChar);
            return new OptimizationState(!File.Exists(hiberFile), available, File.Exists(hiberFile) ? "hiberfil.sys presente" : "hibernação aparentemente desativada");
        }
        catch (Exception exception)
        {
            return new OptimizationState(false, false, exception.Message);
        }
    }

    private static OptimizationState ReadMemoryCompression()
    {
        var output = RunCapture("powershell.exe", "-NoProfile -NonInteractive -Command \"try { (Get-MMAgent).MemoryCompression } catch { 'Unknown' }\"");
        if (output.ExitCode != 0 || output.Output.Contains("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return new OptimizationState(false, false, "Get-MMAgent indisponível");
        }
        var enabled = output.Output.Contains("True", StringComparison.OrdinalIgnoreCase);
        return new OptimizationState(!enabled, true, enabled ? "Memory Compression está ativa" : "Memory Compression está desativada");
    }

    private static OptimizationState ReadServiceOptimization(string serviceName, string displayName)
    {
        var state = ReadServiceDisabledAndStopped(serviceName);
        return new OptimizationState(state.Optimized, state.Available, state.Optimized
            ? $"{displayName}: inicialização desativada e serviço parado"
            : $"{displayName}: inicialização ou execução ainda ativa");
    }

    private static (bool Available, bool Optimized) ReadServiceDisabledAndStopped(string serviceName)
    {
        const string servicePath = @"SYSTEM\CurrentControlSet\Services\";
        var start = ReadDword(Registry.LocalMachine, servicePath + serviceName, "Start");
        if (!start.HasValue) return (false, false);
        var running = IsServiceRunning(serviceName);
        return (true, start.Value == 4 && !running);
    }

    private static bool IsServiceRunning(string serviceName)
    {
        var result = RunCapture("sc.exe", $"query \"{serviceName}\"");
        return result.Output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
    }

    private static uint? ReadDword(RegistryKey root, string path, string valueName)
    {
        try
        {
            using var key = root.OpenSubKey(path, writable: false);
            var value = key?.GetValue(valueName);
            return value switch
            {
                int integer => unchecked((uint)integer),
                uint unsigned => unsigned,
                long longValue => unchecked((uint)longValue),
                _ => null
            };
        }
        catch { return null; }
    }

    private static CommandResult RunCapture(string fileName, string arguments)
    {
        var result = ProcessRunner.RunCommand(fileName, arguments, elevated: false, timeoutMs: 5000, encoding: Encoding.UTF8);
        return new CommandResult(result.Success ? 0 : result.ExitCode, result.Combined);
    }

    private sealed record CommandResult(int ExitCode, string Output);
}
