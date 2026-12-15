using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DlrowOptimizer;

public static class NativeWin32
{
    public const uint SERVICE_DISABLED=4, SERVICE_DEMAND_START=3, SERVICE_AUTO_START=2;
    [DllImport("advapi32.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern IntPtr OpenSCManager(string? machine,string? db,uint access);
    [DllImport("advapi32.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern IntPtr OpenService(IntPtr scm,string name,uint access);
    [DllImport("advapi32.dll", SetLastError=true)] static extern bool ChangeServiceConfig(IntPtr svc,uint type,uint start,uint err,IntPtr path,IntPtr group,IntPtr tag,IntPtr deps,IntPtr account,IntPtr password,IntPtr display);
    [DllImport("advapi32.dll", SetLastError=true)] static extern bool CloseServiceHandle(IntPtr h);
    [DllImport("powrprof.dll", SetLastError=true)] static extern uint PowerSetActiveScheme(IntPtr user, ref Guid scheme);
    [DllImport("powrprof.dll", SetLastError=true)] static extern uint PowerGetActiveScheme(IntPtr user,out IntPtr scheme);
    [DllImport("powrprof.dll")] static extern uint PowerFreeMemory(IntPtr memory);
    [DllImport("ntdll.dll", ExactSpelling = true)]
    static extern int NtSetTimerResolution(uint desiredResolution, [MarshalAs(UnmanagedType.U1)] bool setResolution, out uint currentResolution);
    [DllImport("ntdll.dll", ExactSpelling = true)]
    // Native API order is maximum interval first, then minimum interval.
    static extern int NtQueryTimerResolution(out uint maximumResolution, out uint minimumResolution, out uint currentResolution);

    public static (bool Success, string Message) SetServiceStartupTypeNative(string serviceName, uint startType)
    {
        if (string.IsNullOrWhiteSpace(serviceName) || startType > SERVICE_DISABLED)
            return (false, "Parâmetros de serviço inválidos.");

        if (NativeCoreBridge.IsAvailable)
            return NativeCoreBridge.SetServiceStartupType(serviceName, startType);

        var scm = OpenSCManager(null, null, 0x0001); // SC_MANAGER_CONNECT only
        if (scm == IntPtr.Zero)
            return (false, "OpenSCManager falhou: " + Marshal.GetLastWin32Error());

        var service = OpenService(scm, serviceName, 0x0002); // SERVICE_CHANGE_CONFIG only
        if (service == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            CloseServiceHandle(scm);
            return (false, "OpenService falhou: " + error);
        }

        try
        {
            var ok = ChangeServiceConfig(service, 0, startType, 0, IntPtr.Zero, IntPtr.Zero,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            return ok
                ? (true, "Tipo de inicialização do serviço atualizado.")
                : (false, "ChangeServiceConfig falhou: " + Marshal.GetLastWin32Error());
        }
        finally
        {
            CloseServiceHandle(service);
            CloseServiceHandle(scm);
        }
    }

    public static bool SetActivePowerSchemeNative(Guid scheme)
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (NativeCoreBridge.IsAvailable)
            return NativeCoreBridge.SetActivePowerScheme(scheme.ToString("B")).Success;
        return PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
    }

    public static Guid GetActivePowerSchemeNative()
    {
        if (!OperatingSystem.IsWindows()) return Guid.Empty;
        if (NativeCoreBridge.IsAvailable)
        {
            var native = NativeCoreBridge.GetActivePowerScheme();
            if (native.Success && Guid.TryParse(native.Guid, out var nativeGuid))
                return nativeGuid;
        }

        var result = PowerGetActiveScheme(IntPtr.Zero, out var pointer);
        if (result != 0 || pointer == IntPtr.Zero) return Guid.Empty;
        try { return Marshal.PtrToStructure<Guid>(pointer); }
        finally { PowerFreeMemory(pointer); }
    }
    public static bool SetKernelTimerResolution(bool enable, out double currentMs)
    {
        currentMs = 0;
        if (!OperatingSystem.IsWindows()) return false;

        // Prefer the canonical C++ core when it is built and passes its ABI check.
        if (NativeCoreBridge.IsAvailable)
        {
            var native = NativeCoreBridge.SetTimerResolution(enable);
            currentMs = native.CurrentMs;
            return native.Success;
        }

        // Real Win32/NT fallback for development and installations where the optional core is absent.
        var status = NtSetTimerResolution(5_000, enable, out var current);
        currentMs = current / 10_000.0;
        return status == 0;
    }

    public static (double min, double max, double current) GetKernelTimerResolution()
    {
        if (!OperatingSystem.IsWindows()) return (0, 0, 0);

        if (NativeCoreBridge.IsAvailable)
        {
            var native = NativeCoreBridge.QueryTimerResolution();
            if (native.Success) return (native.MinMs, native.MaxMs, native.CurrentMs);
        }

        var status = NtQueryTimerResolution(out var maximum, out var minimum, out var current);
        if (status != 0 || minimum == 0 || maximum < minimum || current < minimum || current > maximum)
            return (0, 0, 0);
        return (minimum / 10_000.0, maximum / 10_000.0, current / 10_000.0);
    }


}
