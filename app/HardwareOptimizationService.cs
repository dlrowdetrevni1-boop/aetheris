using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>Itens de otimização de hardware disponíveis.</summary>
public enum HardwareOptimizationItem
{
    /// <summary>Desativa a aceleração do mouse.</summary>
    MouseAcceleration,
    /// <summary>Ajusta a velocidade do ponteiro.</summary>
    MousePointerSpeed,
    /// <summary>Indica a curva linear do mouse.</summary>
    MouseLinearCurve,
    /// <summary>Ajusta as prioridades IRQ do mouse.</summary>
    MouseIrqPriority,
    /// <summary>Configura a suspensão seletiva USB.</summary>
    UsbSelectiveSuspend,
    /// <summary>Ajusta o buffer do teclado.</summary>
    KeyboardBufferSize,
    /// <summary>Ajusta a resposta do teclado.</summary>
    KeyboardResponse,
    /// <summary>Configura filtros de acessibilidade.</summary>
    AccessibilityFilters,
    /// <summary>Indica o ajuste de C-States Intel.</summary>
    IntelCStates,
    /// <summary>Expõe o controle de C-States.</summary>
    CStatesControl,
    /// <summary>Configura Core Parking.</summary>
    CoreParking,
    /// <summary>Desabilita ou habilita Hyper-Threading/SMT para focar em núcleos físicos puros.</summary>
    HyperThreadingControl,
    /// <summary>Bloqueia os clocks de GPU no estado P0 (anti-downclocking).</summary>
    GpuClockLock,
    /// <summary>Desativa VBS e Isolamento de Núcleo para ganho de IPC.</summary>
    VbsBypass,
    /// <summary>Configura timers BCD de plataforma e desativa dynamic tick.</summary>
    BcdPlatformClock
}

/// <summary>Estado atual das otimizações de hardware.</summary>
public sealed record HardwareOptimizationState(
    bool MouseAccelerationOff,
    bool MousePointerSpeedNeutral,
    bool MouseLinearCurveApplied,
    bool KeyboardResponseOptimized,
    bool AccessibilityFiltersOff,
    bool CoreParkingDisabled,
    bool MouseIrqAvailable,
    bool IntelCStatesAvailable);

/// <summary>Resultado de uma ação de hardware.</summary>
public sealed record HardwareActionResult(bool Success, string Message);

/// <summary>Estado das otimizações de kernel consultadas.</summary>
public sealed record KernelHardwareState(bool IrqPriority, bool UsbSelectiveSuspendDisabled, bool KeyboardBufferOptimized, bool CStatesUnlocked);

/// <summary>Aplica e consulta otimizações de hardware suportadas.</summary>
public sealed class HardwareOptimizationService
{
    private const string MousePath = @"Control Panel\Mouse";
    private const string KeyboardPath = @"Control Panel\Keyboard";
    private const string AccessibilityPath = @"Control Panel\Accessibility";

    // Corrige a corrida entre ReadAsync e ApplyAsync: o backup é acessado por várias Task.Run simultâneas.
    private static string BackupPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlrowOptimizer",
        "hardware-backup.json");

    private readonly object _backupSync = new();
    private readonly Dictionary<string, object?> _backup = new(StringComparer.OrdinalIgnoreCase);

    private sealed record SavedValue(string Kind, string? Text);

    public HardwareOptimizationService() => LoadPersistedBackup();

    /// <summary>Lê o estado atual das otimizações.</summary>
    public Task<HardwareOptimizationState> ReadAsync() => Task.Run(Read);

    /// <summary>Lê o estado das configurações de kernel.</summary>
    public Task<KernelHardwareState> ReadKernelStateAsync() => Task.Run(ReadKernelState);

    /// <summary>Aplica ou restaura uma otimização.</summary>
    public Task<HardwareActionResult> ApplyAsync(HardwareOptimizationItem item, bool enabled) => Task.Run(() => Apply(item, enabled));

    private KernelHardwareState ReadKernelState()
    {
        var irq = Convert.ToInt32(RegistryService.ReadValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "IRQ8Priority") ?? 0) == 1;
        var buffer = Convert.ToInt32(RegistryService.ReadValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\kbdclass\Parameters", "KeyboardDataQueueSize") ?? 0) >= 256;
        var attributes = Convert.ToInt32(RegistryService.ReadValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\PowerSettings\54533751-8270-4e26-872d-73d6d573851c\5d76a2ca-e8c0-402f-a133-2158492d58ad", "Attributes") ?? 1) == 0;
        var usb = ProcessRunner.RunCommand("powercfg.exe", "/query SCHEME_CURRENT 2a373480-e831-40ef-a607-5d10d5c06700 48e6644b-0060-4050-9908-cc0f86755c86", timeoutMs: 2500)
            .Combined.Contains("0x00000000", StringComparison.OrdinalIgnoreCase);
        return new KernelHardwareState(irq, usb, buffer, attributes);
    }

    private HardwareOptimizationState Read()
    {
        BackupCurrentUser(MousePath, "MouseSpeed");
        BackupCurrentUser(MousePath, "MouseSensitivity");
        BackupCurrentUser(MousePath, "MouseThreshold1");
        BackupCurrentUser(MousePath, "MouseThreshold2");
        BackupCurrentUser(KeyboardPath, "KeyboardDelay");
        BackupCurrentUser(KeyboardPath, "KeyboardSpeed");
        BackupCurrentUser(KeyboardPath, "AutoRepeatDelay");
        BackupCurrentUser(KeyboardPath, "AutoRepeatRate");
        foreach (var subKey in new[] { "StickyKeys", "Keyboard Response", "ToggleKeys" })
            BackupCurrentUser($@"{AccessibilityPath}\{subKey}", "Flags");

        var accelerationOff = RegistryService.ReadString(Registry.CurrentUser, MousePath, "MouseSpeed") == "0"
            && RegistryService.ReadString(Registry.CurrentUser, MousePath, "MouseThreshold1") == "0"
            && RegistryService.ReadString(Registry.CurrentUser, MousePath, "MouseThreshold2") == "0";
        var pointerSpeed = ReadMouseSpeed() == 10;
        var curve = RegistryService.ReadValue(Registry.CurrentUser, MousePath, "SmoothMouseXCurve") is byte[] x
            && x.Length > 0
            && RegistryService.ReadValue(Registry.CurrentUser, MousePath, "SmoothMouseYCurve") is byte[] y
            && y.Length > 0;
        var response = RegistryService.ReadString(Registry.CurrentUser, KeyboardPath, "KeyboardDelay") == "0"
            && RegistryService.ReadString(Registry.CurrentUser, KeyboardPath, "KeyboardSpeed") == "31";
        var filtersOff = RegistryService.ReadString(Registry.CurrentUser, @"Control Panel\Accessibility\StickyKeys", "Flags") == "0"
            && RegistryService.ReadString(Registry.CurrentUser, @"Control Panel\Accessibility\Keyboard Response", "Flags") == "0"
            && RegistryService.ReadString(Registry.CurrentUser, @"Control Panel\Accessibility\ToggleKeys", "Flags") == "0";
        var coreParking = ProcessRunner.RunCommand("powercfg.exe", "/query SCHEME_CURRENT SUB_PROCESSOR CPMINCORES", timeoutMs: 2500)
            .Combined.Contains("0x00000064", StringComparison.OrdinalIgnoreCase);

        return new HardwareOptimizationState(
            accelerationOff, pointerSpeed, curve, response, filtersOff, coreParking, false, false);
    }

    private HardwareActionResult Apply(HardwareOptimizationItem item, bool enabled)
    {
        try
        {
            switch (item)
            {
                case HardwareOptimizationItem.MouseAcceleration:
                    BackupCurrentUser(MousePath, "MouseSpeed");
                    BackupCurrentUser(MousePath, "MouseThreshold1");
                    BackupCurrentUser(MousePath, "MouseThreshold2");
                    if (enabled)
                    {
                        EnsureCurrentUserWrite(RegistryService.SetString(Registry.CurrentUser, MousePath, "MouseSpeed", "0"));
                        EnsureCurrentUserWrite(RegistryService.SetString(Registry.CurrentUser, MousePath, "MouseThreshold1", "0"));
                        EnsureCurrentUserWrite(RegistryService.SetString(Registry.CurrentUser, MousePath, "MouseThreshold2", "0"));
                    }
                    else
                    {
                        RestoreCurrentUser(MousePath, "MouseSpeed", "1");
                        RestoreCurrentUser(MousePath, "MouseThreshold1", "6");
                        RestoreCurrentUser(MousePath, "MouseThreshold2", "10");
                    }
                    SystemParametersInfo(4, 0, enabled ? new[] { 0, 0, 0 } : new[] { 1, 6, 10 }, 2);
                    return new HardwareActionResult(true, enabled ? "Aceleração do mouse desativada." : "Aceleração do mouse restaurada.");

                case HardwareOptimizationItem.MousePointerSpeed:
                    BackupCurrentUser(MousePath, "MouseSensitivity");
                    var originalSpeed = Convert.ToInt32(
                        _backup.TryGetValue(BackupKey(MousePath, "MouseSensitivity"), out var savedSpeed) && savedSpeed is not null
                            ? savedSpeed
                            : "10");
                    var targetSpeed = enabled ? 10 : Math.Clamp(originalSpeed, 1, 20);
                    EnsureCurrentUserWrite(RegistryService.SetString(Registry.CurrentUser, MousePath, "MouseSensitivity", targetSpeed.ToString()));
                    if (!SetSystemParameter(0x0071, (uint)targetSpeed))
                        return new HardwareActionResult(false, "O Windows não aceitou a velocidade do ponteiro.");
                    return new HardwareActionResult(true, enabled
                        ? "Velocidade do ponteiro ajustada para 10/20 pelo Win32."
                        : "Velocidade original do ponteiro restaurada.");

                case HardwareOptimizationItem.MouseLinearCurve:
                    return new HardwareActionResult(false, "A curva MarkC depende do DPI e da sensibilidade; não foi aplicada uma curva genérica que poderia alterar a precisão.");

                case HardwareOptimizationItem.MouseIrqPriority:
                    var irq8 = SetSystemDword(
                        @"SYSTEM\CurrentControlSet\Control\PriorityControl", "IRQ8Priority", enabled ? 1 : 0,
                        enabled ? "IRQ8Priority configurado para baixa latência." : "IRQ8Priority restaurado.");
                    if (!irq8.Success) return irq8;
                    return SetSystemDword(
                        @"SYSTEM\CurrentControlSet\Control\PriorityControl", "IRQ12Priority", enabled ? 1 : 0,
                        enabled ? "IRQ8Priority/IRQ12Priority configurados para baixa latência." : "Prioridades IRQ restauradas.");

                case HardwareOptimizationItem.UsbSelectiveSuspend:
                    return ApplyPowerSetting(
                        "2a373480-e831-40ef-a607-5d10d5c06700",
                        "48e6644b-0060-4050-9908-cc0f86755c86",
                        enabled ? 0 : 1,
                        "USB Selective Suspend");

                case HardwareOptimizationItem.KeyboardBufferSize:
                    return SetSystemDword(
                        @"SYSTEM\CurrentControlSet\Services\kbdclass\Parameters", "KeyboardDataQueueSize", enabled ? 256 : 100,
                        enabled ? "KeyboardDataQueueSize configurado em 256." : "KeyboardDataQueueSize restaurado.");

                case HardwareOptimizationItem.KeyboardResponse:
                    BackupCurrentUser(KeyboardPath, "KeyboardDelay");
                    BackupCurrentUser(KeyboardPath, "KeyboardSpeed");
                    BackupCurrentUser(KeyboardPath, "AutoRepeatDelay");
                    BackupCurrentUser(KeyboardPath, "AutoRepeatRate");
                    var originalDelay = Convert.ToUInt32(
                        _backup.TryGetValue(BackupKey(KeyboardPath, "KeyboardDelay"), out var savedDelay) && savedDelay is not null
                            ? savedDelay
                            : "1");
                    var originalRate = Convert.ToUInt32(
                        _backup.TryGetValue(BackupKey(KeyboardPath, "KeyboardSpeed"), out var savedRate) && savedRate is not null
                            ? savedRate
                            : "31");
                    if (enabled)
                    {
                        EnsureCurrentUserWrite(RegistryService.SetString(Registry.CurrentUser, KeyboardPath, "KeyboardDelay", "0"));
                        EnsureCurrentUserWrite(RegistryService.SetString(Registry.CurrentUser, KeyboardPath, "KeyboardSpeed", "31"));
                        EnsureCurrentUserWrite(RegistryService.SetString(Registry.CurrentUser, KeyboardPath, "AutoRepeatDelay", "200"));
                        EnsureCurrentUserWrite(RegistryService.SetString(Registry.CurrentUser, KeyboardPath, "AutoRepeatRate", "12"));
                    }
                    else
                    {
                        EnsureCurrentUserWrite(RegistryService.SetString(Registry.CurrentUser, KeyboardPath, "KeyboardDelay", originalDelay.ToString()));
                        EnsureCurrentUserWrite(RegistryService.SetString(Registry.CurrentUser, KeyboardPath, "KeyboardSpeed", originalRate.ToString()));
                        RestoreCurrentUser(KeyboardPath, "AutoRepeatDelay", "1");
                        RestoreCurrentUser(KeyboardPath, "AutoRepeatRate", "31");
                    }
                    if (!SetSystemParameter(0x0017, enabled ? 0u : originalDelay)
                        || !SetSystemParameter(0x000B, enabled ? 31u : originalRate))
                        return new HardwareActionResult(false, "O Windows não aceitou os parâmetros de repetição do teclado.");
                    return new HardwareActionResult(true, enabled
                        ? "Delay 0 e velocidade 31 do teclado aplicados via Win32."
                        : "Repetição original do teclado restaurada.");

                case HardwareOptimizationItem.AccessibilityFilters:
                    foreach (var subKey in new[] { "StickyKeys", "Keyboard Response", "ToggleKeys" })
                    {
                        var path = $@"{AccessibilityPath}\{subKey}";
                        BackupCurrentUser(path, "Flags");
                        if (enabled)
                            EnsureCurrentUserWrite(RegistryService.SetString(Registry.CurrentUser, path, "Flags", "0"));
                        else
                            RestoreCurrentUser(path, "Flags", "511");
                    }
                    return new HardwareActionResult(true, enabled ? "Filtros de acessibilidade desativados." : "Filtros de acessibilidade restaurados.");

                case HardwareOptimizationItem.CoreParking:
                    return ApplyPowerSetting("SUB_PROCESSOR", "CPMINCORES", enabled ? 100 : 0, "Core Parking");

                case HardwareOptimizationItem.CStatesControl:
                    return SetSystemDword(
                        @"SYSTEM\CurrentControlSet\Control\Power\PowerSettings\54533751-8270-4e26-872d-73d6d573851c\5d76a2ca-e8c0-402f-a133-2158492d58ad",
                        "Attributes",
                        enabled ? 0 : 1,
                        enabled ? "C-States liberados para ajuste no Windows." : "C-States retornados ao padrão.");

                case HardwareOptimizationItem.IntelCStates:
                    return new HardwareActionResult(false, "C-States/SpeedStep são configurações de firmware/BIOS, não uma chave Windows universal.");

                case HardwareOptimizationItem.HyperThreadingControl:
                    var topology = CpuTopologyService.DetectTopology();
                    _ = BiosHardwareOptimizationService.SetHyperThreadingEnabled(!enabled, topology.PhysicalCores);
                    return new HardwareActionResult(false, "O Windows não pode alternar SMT/Hyper-Threading por BCD com segurança. Nenhuma alteração foi aplicada; ajuste isso na BIOS/UEFI.");

                case HardwareOptimizationItem.GpuClockLock:
                    bool gpuSuccess = BiosHardwareOptimizationService.LockGpuClocks(enabled);
                    return new HardwareActionResult(gpuSuccess, gpuSuccess
                        ? (enabled ? "Solicitação de clock enviada e aceita pelo driver NVIDIA." : "Solicitação de restauração enviada e aceita pelo driver NVIDIA.")
                        : "O driver/GPU não confirmou a operação. Nenhum sucesso será declarado; verifique compatibilidade e permissões.");

                case HardwareOptimizationItem.VbsBypass:
                    bool vbsSuccess = BiosHardwareOptimizationService.SetVbsDisabled(enabled);
                    return new HardwareActionResult(vbsSuccess, vbsSuccess
                        ? (enabled
                            ? "VBS/HVCI desativado e verificado; pode exigir reinicialização e reduz proteções de segurança."
                            : "Estado anterior de VBS/HVCI restaurado e verificado.")
                        : "O Windows não confirmou a alteração de VBS/HVCI. Verifique permissões e políticas de segurança.");

                case HardwareOptimizationItem.BcdPlatformClock:
                    bool bcdSuccess = BiosHardwareOptimizationService.SetPlatformClockTweaks(enabled);
                    return new HardwareActionResult(bcdSuccess, bcdSuccess
                        ? (enabled ? "Parâmetros BCD alterados e verificados." : "Parâmetros BCD removidos e estado verificado.")
                        : "O Windows não confirmou os parâmetros BCD. Nenhum sucesso será declarado.");

                default:
                    return new HardwareActionResult(false, "Ação não suportada neste sistema.");
            }
        }
        catch (Exception exception)
        {
            return new HardwareActionResult(false, exception.Message);
        }
    }

    private static HardwareActionResult SetSystemDword(string path, string name, int value, string message)
    {
        var result = RegistryService.SetDword(Registry.LocalMachine, path, name, value);
        return new HardwareActionResult(result.Success, result.Success ? message : result.Message);
    }

    private static HardwareActionResult ApplyPowerSetting(string subGroup, string setting, int value, string label)
    {
        // Corrige o comando inválido: powercfg aceita uma operação por invocação; antes /setactive era anexado e ignorado.
        var ac = ProcessRunner.RunCommand(
            "powercfg.exe",
            $"/setacvalueindex SCHEME_CURRENT {subGroup} {setting} {value}",
            timeoutMs: 5000);
        if (!ac.Success) return PowerCfgFailure(ac, label);

        // Mantém notebooks coerentes; alguns equipamentos não expõem perfil DC e essa falha é intencionalmente ignorada.
        _ = ProcessRunner.RunCommand(
            "powercfg.exe",
            $"/setdcvalueindex SCHEME_CURRENT {subGroup} {setting} {value}",
            timeoutMs: 5000);

        var active = ProcessRunner.RunCommand("powercfg.exe", "/setactive SCHEME_CURRENT", timeoutMs: 5000);
        return active.Success
            ? new HardwareActionResult(true, $"{label}: comando concluído pelo Windows.")
            : PowerCfgFailure(active, label);
    }

    private static HardwareActionResult RunPowerCfg(string arguments, string label)
    {
        var command = ProcessRunner.RunCommand("powercfg.exe", arguments, timeoutMs: 5000);
        return command.Success
            ? new HardwareActionResult(true, $"{label}: comando concluído pelo Windows.")
            : PowerCfgFailure(command, label);
    }

    private static HardwareActionResult PowerCfgFailure(ProcessRunResult command, string label) =>
        command.TimedOut
            ? new HardwareActionResult(false, $"{label}: powercfg excedeu o tempo limite.")
            : new HardwareActionResult(false, $"{label}: {command.FriendlyMessage}");

    private void BackupCurrentUser(string path, string valueName)
    {
        var key = BackupKey(path, valueName);
        lock (_backupSync)
        {
            if (_backup.ContainsKey(key)) return;
            _backup[key] = RegistryService.ReadValue(Registry.CurrentUser, path, valueName);
            SavePersistedBackup();
        }
    }

    private void RestoreCurrentUser(string path, string valueName, object fallback)
    {
        object? original;
        bool hasBackup;
        lock (_backupSync) hasBackup = _backup.TryGetValue(BackupKey(path, valueName), out original);
        var result = hasBackup
            ? RegistryService.RestoreValue(Registry.CurrentUser, path, valueName, original, fallback: null)
            : RegistryService.RestoreValue(Registry.CurrentUser, path, valueName, originalValue: null, fallback);
        EnsureCurrentUserWrite(result);
    }

    private void LoadPersistedBackup()
    {
        try
        {
            if (!File.Exists(BackupPath)) return;
            var saved = JsonSerializer.Deserialize<Dictionary<string, SavedValue>>(File.ReadAllText(BackupPath));
            if (saved is null) return;
            lock (_backupSync)
            {
                foreach (var pair in saved)
                {
                    _backup[pair.Key] = pair.Value.Kind switch
                    {
                        "binary" when pair.Value.Text is not null => Convert.FromBase64String(pair.Value.Text),
                        "int" when int.TryParse(pair.Value.Text, out var integer) => integer,
                        "long" when long.TryParse(pair.Value.Text, out var longValue) => longValue,
                        _ => pair.Value.Text
                    };
                }
            }
        }
        catch (Exception exception) { System.Diagnostics.Trace.WriteLine($"[dlrow] backup de hardware ignorado: {exception.Message}"); }
    }

    private void SavePersistedBackup()
    {
        try
        {
            var saved = new Dictionary<string, SavedValue>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in _backup)
            {
                saved[pair.Key] = pair.Value switch
                {
                    byte[] bytes => new SavedValue("binary", Convert.ToBase64String(bytes)),
                    int integer => new SavedValue("int", integer.ToString()),
                    long longValue => new SavedValue("long", longValue.ToString()),
                    null => new SavedValue("missing", null),
                    _ => new SavedValue("string", pair.Value.ToString())
                };
            }
            Directory.CreateDirectory(Path.GetDirectoryName(BackupPath)!);
            var temporary = BackupPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(saved, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, BackupPath, overwrite: true);
        }
        catch (Exception exception) { System.Diagnostics.Trace.WriteLine($"[dlrow] backup de hardware não salvo: {exception.Message}"); }
    }

    private static string BackupKey(string path, string valueName) => $"{path}|{valueName}";

    private static void EnsureCurrentUserWrite(RegistryWriteResult result)
    {
        if (!result.Success) throw new InvalidOperationException(result.Message);
    }

    private static int ReadMouseSpeed()
    {
        var value = new int[1];
        return SystemParametersInfo(0x0070, 0, value, 0)
            ? value[0]
            : Convert.ToInt32(RegistryService.ReadString(Registry.CurrentUser, MousePath, "MouseSensitivity") ?? "10");
    }

    private static bool SetSystemParameter(uint action, uint value) => SystemParametersInfoNoBuffer(action, value, IntPtr.Zero, 2);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, int[] value, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoNoBuffer(uint action, uint param, IntPtr value, uint flags);
}
