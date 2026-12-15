using System.Runtime.InteropServices;

namespace DlrowOptimizer;

internal static class NativeCoreBridge
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeResult
    {
        public int Code;
        public uint Win32Error;
        public int NtStatus;
    }

    [DllImport("dlrow-core.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern uint DlrowCore_GetAbiVersion();

    [DllImport("dlrow-core.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern NativeResult DlrowCore_SetServiceStartType(string serviceName, uint startType);

    [DllImport("dlrow-core.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern NativeResult DlrowCore_StopService(string serviceName);

    [DllImport("dlrow-core.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern NativeResult DlrowCore_QueryService(string serviceName, out uint startType, out uint state);

    [DllImport("dlrow-core.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern NativeResult DlrowCore_SetTimerResolution(uint desired100ns, int enable, out uint current100ns);

    [DllImport("dlrow-core.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern NativeResult DlrowCore_QueryTimerResolution(out uint minimum100ns, out uint maximum100ns, out uint current100ns);

    [DllImport("dlrow-core.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern NativeResult DlrowCore_GetActivePowerScheme([Out] char[] guidBuffer, uint guidBufferCount);

    [DllImport("dlrow-core.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern NativeResult DlrowCore_SetActivePowerScheme(string guidText);

    public static bool IsAvailable
    {
        get
        {
            try { return DlrowCore_GetAbiVersion() == 0x00010000u; }
            catch (DllNotFoundException) { return false; }
            catch (BadImageFormatException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }
    }

    public static (bool Success, string Message) SetServiceStartupType(string serviceName, uint startType)
    {
        try
        {
            var result = DlrowCore_SetServiceStartType(serviceName, startType);
            return ToResult(result, $"Inicialização de {serviceName} atualizada pelo Core C++.");
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            return (false, "Core C++ indisponível.");
        }
    }

    public static (bool Success, string Message) StopService(string serviceName)
    {
        try
        {
            var result = DlrowCore_StopService(serviceName);
            return ToResult(result, $"Parada de {serviceName} solicitada pelo Core C++.");
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            return (false, "Core C++ indisponível.");
        }
    }

    public static (bool Success, string Message, uint StartType, uint State) QueryService(string serviceName)
    {
        try
        {
            var result = DlrowCore_QueryService(serviceName, out var startType, out var state);
            var converted = ToResult(result, $"Estado de {serviceName} lido pelo Core C++.");
            return (converted.Success, converted.Message, startType, state);
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            return (false, "Core C++ indisponível.", 0, 0);
        }
    }

    public static (bool Success, string Message, double CurrentMs) SetTimerResolution(bool enable)
    {
        try
        {
            var result = DlrowCore_SetTimerResolution(5000, enable ? 1 : 0, out var current);
            var converted = ToResult(result, "Resolução do timer atualizada pelo Core C++.");
            return (converted.Success, converted.Message, current / 10000.0);
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            return (false, "Core C++ indisponível.", 0);
        }
    }

    public static (bool Success, string Message, double MinMs, double MaxMs, double CurrentMs) QueryTimerResolution()
    {
        try
        {
            var result = DlrowCore_QueryTimerResolution(out var min, out var max, out var current);
            var converted = ToResult(result, "Resolução do timer lida pelo Core C++.");
            return (converted.Success, converted.Message, min / 10000.0, max / 10000.0, current / 10000.0);
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            return (false, "Core C++ indisponível.", 0, 0, 0);
        }
    }

    public static (bool Success, string Message, string? Guid) GetActivePowerScheme()
    {
        try
        {
            var buffer = new char[64];
            var result = DlrowCore_GetActivePowerScheme(buffer, (uint)buffer.Length);
            var converted = ToResult(result, "Plano de energia lido pelo Core C++.");
            return (converted.Success, converted.Message, converted.Success ? new string(buffer).TrimEnd('\0') : null);
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            return (false, "Core C++ indisponível.", null);
        }
    }

    public static (bool Success, string Message) SetActivePowerScheme(string guid)
    {
        try
        {
            var result = DlrowCore_SetActivePowerScheme(guid);
            return ToResult(result, "Plano de energia ativado pelo Core C++.");
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            return (false, "Core C++ indisponível.");
        }
    }

    private static (bool Success, string Message) ToResult(NativeResult result, string successMessage)
    {
        if (result.Code == 0) return (true, successMessage);
        return (false, $"Core C++ recusou a operação. Win32={result.Win32Error}, NTSTATUS=0x{result.NtStatus:X8}.");
    }
}
