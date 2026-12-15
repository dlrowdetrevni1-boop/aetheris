using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>
/// Leitura e aplicação explícita de ajustes documentados do Windows.
/// As consultas não dependem de arquivos da aplicação e devem ser executadas fora da UI thread.
/// </summary>
public sealed class LowLevelOptimizationService
{
    private const uint TimerResolutionHalfMillisecond = 5_000;
    private const string PriorityControlPath = @"SYSTEM\CurrentControlSet\Control\PriorityControl";
    private const string GraphicsDriversPath = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
    private const string MemoryManagementPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management";
    private const string MultimediaProfilePath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
    private const string TcpParametersPath = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters";
    private const string TcpInterfacesPath = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
    private const string KeyboardPath = @"Control Panel\Keyboard";
    private const string MousePath = @"Control Panel\Mouse";
    private const string BcdCurrentObject = "{current}";
    private const string PciExpressSubgroup = "501a4d13-42af-4429-9fd1-a8218c268e20";
    private const string LinkStatePowerManagementSetting = "ee12f906-d277-404b-b6da-e5fa1a576df5";

    public bool IsTimerResolutionApplied()
    {
        var (_, _, currentMs) = NativeWin32.GetKernelTimerResolution();
        return currentMs > 0 && Math.Abs(currentMs - 0.5) < 0.05;
    }

    public bool TrySetTimerResolution(bool enabled)
    {
        return NativeWin32.SetKernelTimerResolution(enabled, out _);
    }

    public bool IsMsiModeActiveForGpu(List<PciMsiDevice>? devices = null) =>
        (devices ?? MsiInterruptService.ScanPciDevices())
            .Any(device =>
                device.DeviceClass.Equals("GPU (Vídeo)", StringComparison.OrdinalIgnoreCase) &&
                device.MsiSupported);

    public bool IsMsiModeActiveForNetwork(List<PciMsiDevice>? devices = null) =>
        (devices ?? MsiInterruptService.ScanPciDevices())
            .Any(device =>
                device.DeviceClass.Equals("NIC (Rede)", StringComparison.OrdinalIgnoreCase) &&
                device.MsiSupported);

    public bool IsMsiPriorityHighForGpu(List<PciMsiDevice>? devices = null) =>
        (devices ?? MsiInterruptService.ScanPciDevices())
            .Any(device =>
                device.DeviceClass.Equals("GPU (Vídeo)", StringComparison.OrdinalIgnoreCase) &&
                device.MsiSupported &&
                device.DevicePriority == 3);

    public bool IsMsiPriorityHighForNetwork(List<PciMsiDevice>? devices = null) =>
        (devices ?? MsiInterruptService.ScanPciDevices())
            .Any(device =>
                device.DeviceClass.Equals("NIC (Rede)", StringComparison.OrdinalIgnoreCase) &&
                device.MsiSupported &&
                device.DevicePriority == 3);

    public bool IsInterruptAffinityConfiguredForGpu(List<PciMsiDevice>? devices = null) =>
        IsInterruptAffinityConfigured("GPU (Vídeo)", devices);

    public bool IsInterruptAffinityConfiguredForNetwork(List<PciMsiDevice>? devices = null) =>
        IsInterruptAffinityConfigured("NIC (Rede)", devices);

    public bool IsWin32PrioritySeparated() =>
        ReadDword(Registry.LocalMachine, PriorityControlPath, "Win32PrioritySeparation") == 0x26;

    public bool IsDynamicTickDisabled() =>
        ReadBcdCurrentValue("disabledynamictick").Equals("Yes", StringComparison.OrdinalIgnoreCase);

    public bool IsHardwareAcceleratedGpuSchedulingEnabled() =>
        ReadDword(Registry.LocalMachine, GraphicsDriversPath, "HwSchMode") == 2;

    public bool IsPagingExecutiveDisabled() =>
        ReadDword(Registry.LocalMachine, MemoryManagementPath, "DisablePagingExecutive") == 1;

    public bool IsPciExpressLinkStatePowerManagementDisabled()
    {
        var scheme = NativeWin32.GetActivePowerSchemeNative();
        if (scheme == Guid.Empty)
            return false;

        var path = $@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes\{scheme:D}\{PciExpressSubgroup}\{LinkStatePowerManagementSetting}";
        return ReadDword(Registry.LocalMachine, path, "ACSettingIndex") == 0 &&
               ReadDword(Registry.LocalMachine, path, "DCSettingIndex") == 0;
    }

    public bool IsNagleDisabledForAllInterfaces()
    {
        var interfaces = RegistryService.EnumerateSubKeyNames(Registry.LocalMachine, TcpInterfacesPath);
        if (interfaces.Count == 0)
            return false;

        var configured = interfaces.Where(name =>
        {
            var p = $@"{TcpInterfacesPath}\{name}";
            return RegistryService.ReadValue(Registry.LocalMachine, p, "DhcpIPAddress") is not null
                   || RegistryService.ReadValue(Registry.LocalMachine, p, "IPAddress") is not null;
        }).ToList();

        if (configured.Count == 0)
            return false;

        return configured.All(interfaceName =>
            ReadDword(Registry.LocalMachine, $@"{TcpInterfacesPath}\{interfaceName}", "TcpAckFrequency") == 1 &&
            ReadDword(Registry.LocalMachine, $@"{TcpInterfacesPath}\{interfaceName}", "TCPNoDelay") == 1);
    }

    public bool IsSystemResponsivenessZero() =>
        ReadDword(Registry.LocalMachine, MultimediaProfilePath, "SystemResponsiveness") == 0;

    public bool IsReceiveSideScalingEnabled() =>
        ReadDword(Registry.LocalMachine, TcpParametersPath, "EnableRSS") == 1;

    public bool IsKeyboardResponseOptimized() =>
        ReadString(Registry.CurrentUser, KeyboardPath, "KeyboardDelay") == "0" &&
        ReadString(Registry.CurrentUser, KeyboardPath, "KeyboardSpeed") == "31";

    public bool IsMouseAccelerationDisabled() =>
        ReadString(Registry.CurrentUser, MousePath, "MouseSpeed") == "0" &&
        ReadString(Registry.CurrentUser, MousePath, "MouseThreshold1") == "0" &&
        ReadString(Registry.CurrentUser, MousePath, "MouseThreshold2") == "0";

    public bool IsInputOptimizationApplied() =>
        IsKeyboardResponseOptimized() && IsMouseAccelerationDisabled();

    public bool ApplyWin32PrioritySeparation() =>
        WriteDword(Registry.LocalMachine, PriorityControlPath, "Win32PrioritySeparation", 0x26) &&
        IsWin32PrioritySeparated();

    public bool ApplyHardwareAcceleratedGpuScheduling() =>
        WriteDword(Registry.LocalMachine, GraphicsDriversPath, "HwSchMode", 2) &&
        IsHardwareAcceleratedGpuSchedulingEnabled();

    public bool ApplyPagingExecutive() =>
        WriteDword(Registry.LocalMachine, MemoryManagementPath, "DisablePagingExecutive", 1) &&
        IsPagingExecutiveDisabled();

    public bool ApplySystemResponsiveness() =>
        WriteDword(Registry.LocalMachine, MultimediaProfilePath, "SystemResponsiveness", 0) &&
        IsSystemResponsivenessZero();

    public bool ApplyPciExpressLinkStatePowerManagement()
    {
        var scheme = NativeWin32.GetActivePowerSchemeNative();
        if (scheme == Guid.Empty)
            return false;

        var path = $@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes\{scheme:D}\{PciExpressSubgroup}\{LinkStatePowerManagementSetting}";
        return WriteDword(Registry.LocalMachine, path, "ACSettingIndex", 0) &&
               WriteDword(Registry.LocalMachine, path, "DCSettingIndex", 0) &&
               IsPciExpressLinkStatePowerManagementDisabled();
    }

    public bool ApplyReceiveSideScaling() =>
        WriteDword(Registry.LocalMachine, TcpParametersPath, "EnableRSS", 1) &&
        IsReceiveSideScalingEnabled();

    public bool ApplyInputOptimization()
    {
        var keyboard = WriteString(Registry.CurrentUser, KeyboardPath, "KeyboardDelay", "0") &&
                       WriteString(Registry.CurrentUser, KeyboardPath, "KeyboardSpeed", "31");
        var mouse = WriteString(Registry.CurrentUser, MousePath, "MouseSpeed", "0") &&
                    WriteString(Registry.CurrentUser, MousePath, "MouseThreshold1", "0") &&
                    WriteString(Registry.CurrentUser, MousePath, "MouseThreshold2", "0");

        return keyboard && mouse && IsInputOptimizationApplied();
    }

    public bool ApplyNagleOptimization()
    {
        var interfaces = RegistryService.EnumerateSubKeyNames(Registry.LocalMachine, TcpInterfacesPath);
        if (interfaces.Count == 0)
            return false;

        var modifiedAny = false;
        foreach (var interfaceName in interfaces)
        {
            var path = $@"{TcpInterfacesPath}\{interfaceName}";
            var hasIp = RegistryService.ReadValue(Registry.LocalMachine, path, "DhcpIPAddress") is not null
                        || RegistryService.ReadValue(Registry.LocalMachine, path, "IPAddress") is not null;
            if (!hasIp)
                continue;

            if (!WriteDword(Registry.LocalMachine, path, "TcpAckFrequency", 1) ||
                !WriteDword(Registry.LocalMachine, path, "TCPNoDelay", 1))
            {
                return false;
            }
            modifiedAny = true;
        }

        return modifiedAny && IsNagleDisabledForAllInterfaces();
    }

    public bool TrySetDynamicTickDisabled(bool disabled)
    {
        var result = ProcessRunner.RunCommand(
            "bcdedit.exe",
            $"/set {{current}} disabledynamictick {(disabled ? "yes" : "no")}",
            elevated: false,
            timeoutMs: 5_000);

        return result.Success && IsDynamicTickDisabled() == disabled;
    }

    public bool ApplyMsiModeForDevice(PciMsiDevice device, bool enabled = true)
    {
        var result = MsiInterruptService.EnableMsiMode(device, enabled, priority: enabled ? 3 : 0);
        return result.Success && ReadMsiState(device, out var msi, out var priority) &&
               msi == enabled && (!enabled || priority == 3);
    }

    public bool ApplyInterruptAffinityForDevice(PciMsiDevice device)
    {
        if (!TryBuildAffinityMask(out var mask))
            return false;

        var affinityPath = $@"{device.RegistryPath}\AffinityPolicy";
        var policy = WriteDword(Registry.LocalMachine, affinityPath, "DevicePolicy", 0);
        var assignment = RegistryService.SetBinary(
            Registry.LocalMachine,
            affinityPath,
            "AssignmentSetOverride",
            BitConverter.GetBytes(mask));

        return policy && assignment.Success &&
               IsInterruptAffinityConfigured(device);
    }

    public LowLevelOptimizationState ReadState()
    {
        var devices = MsiInterruptService.ScanPciDevices();
        return new LowLevelOptimizationState(
            IsTimerResolutionApplied(),
            IsMsiModeActiveForGpu(devices),
            IsMsiModeActiveForNetwork(devices),
            IsInterruptAffinityConfiguredForGpu(devices),
            IsInterruptAffinityConfiguredForNetwork(devices),
            IsWin32PrioritySeparated(),
            IsDynamicTickDisabled(),
            IsHardwareAcceleratedGpuSchedulingEnabled(),
            IsPagingExecutiveDisabled(),
            IsPciExpressLinkStatePowerManagementDisabled(),
            IsNagleDisabledForAllInterfaces(),
            IsSystemResponsivenessZero(),
            IsReceiveSideScalingEnabled(),
            IsKeyboardResponseOptimized(),
            IsMouseAccelerationDisabled());
    }

    public Task<LowLevelOptimizationState> ReadStateAsync(CancellationToken cancellationToken = default) =>
        Task.Run(ReadState, cancellationToken);

    private bool IsInterruptAffinityConfigured(string deviceClass, List<PciMsiDevice>? devices = null)
    {
        var scan = devices ?? MsiInterruptService.ScanPciDevices();
        foreach (var device in scan
                     .Where(item => item.DeviceClass.Equals(deviceClass, StringComparison.OrdinalIgnoreCase)))
        {
            var policyPath = $@"{device.RegistryPath}\AffinityPolicy";
            var mask = RegistryService.ReadBinary(Registry.LocalMachine, policyPath, "AssignmentSetOverride");
            if (mask is { Length: > 0 } && HasProcessorOutsideCoreZero(mask))
                return true;
        }

        return false;
    }

    private static bool IsInterruptAffinityConfigured(PciMsiDevice device)
    {
        var policyPath = $@"{device.RegistryPath}\AffinityPolicy";
        var mask = RegistryService.ReadBinary(Registry.LocalMachine, policyPath, "AssignmentSetOverride");
        return mask is { Length: > 0 } && HasProcessorOutsideCoreZero(mask);
    }

    private static bool ReadMsiState(PciMsiDevice device, out bool msi, out int priority)
    {
        msi = ReadDword(Registry.LocalMachine, device.RegistryPath, "MSISupported") == 1;
        priority = ReadDword(Registry.LocalMachine, device.RegistryPath, "DevicePriority") ?? 0;
        return RegistryService.KeyExists(Registry.LocalMachine, device.RegistryPath);
    }

    private static bool TryBuildAffinityMask(out ulong mask)
    {
        mask = 0;
        var processorCount = Environment.ProcessorCount;
        if (processorCount < 2)
            return false;

        var usableBits = Math.Min(processorCount, 64);
        for (var bit = 1; bit < usableBits; bit++)
            mask |= 1UL << bit;

        return mask != 0;
    }

    private static bool HasProcessorOutsideCoreZero(byte[] value)
    {
        if (value.Length >= sizeof(ulong))
        {
            var mask = BitConverter.ToUInt64(value, 0);
            return (mask & ~1UL) != 0;
        }

        if (value.Length >= sizeof(uint))
        {
            var mask = BitConverter.ToUInt32(value, 0);
            return (mask & ~1U) != 0;
        }

        return value.Any(item => item > 1);
    }


    private static int? ReadDword(RegistryKey root, string path, string name) =>
        RegistryService.ReadDword(root, path, name);

    private static string ReadString(RegistryKey root, string path, string name) =>
        RegistryService.ReadString(root, path, name) ?? string.Empty;

    private static bool WriteDword(RegistryKey root, string path, string name, int value) =>
        RegistryService.SetDword(root, path, name, value).Success;

    private static bool WriteString(RegistryKey root, string path, string name, string value) =>
        RegistryService.SetString(root, path, name, value).Success;

    private static string ReadBcdCurrentValue(string element)
    {
        var result = ProcessRunner.RunCommand(
            "bcdedit.exe",
            $"/enum {BcdCurrentObject}",
            elevated: false,
            timeoutMs: 2_000);
        if (!result.Success)
            return string.Empty;

        var match = Regex.Match(
            result.Output,
            $@"(?im)^\s*{Regex.Escape(element)}\s+(?<value>Yes|No)\s*$");
        return match.Success ? match.Groups["value"].Value : string.Empty;
    }
}

public sealed record LowLevelOptimizationState(
    bool TimerResolutionApplied,
    bool MsiModeActiveForGpu,
    bool MsiModeActiveForNetwork,
    bool InterruptAffinityConfiguredForGpu,
    bool InterruptAffinityConfiguredForNetwork,
    bool Win32PrioritySeparated,
    bool DynamicTickDisabled,
    bool HardwareAcceleratedGpuSchedulingEnabled,
    bool PagingExecutiveDisabled,
    bool PciExpressLinkStatePowerManagementDisabled,
    bool NagleDisabledForAllInterfaces,
    bool SystemResponsivenessZero,
    bool ReceiveSideScalingEnabled,
    bool KeyboardResponseOptimized,
    bool MouseAccelerationDisabled);
