using System.Diagnostics;
using System.Management;

namespace DlrowOptimizer;

public sealed record HardwareTelemetrySnapshot(
    string CpuName, string CpuClock, string CpuTemperature, double? CpuUsage,
    string GpuName, string GpuClock, string GpuTemperature, double GpuUsage, bool GpuUsageAvailable)
{
    public static HardwareTelemetrySnapshot Empty { get; } = new(
        "Processador não identificado", "Não disponível", "Não exposta pelo Windows", null,
        "GPU não identificada", "Não exposto pelo driver", "Não exposta pelo driver", 0, false);
}

public sealed class HardwareTelemetryService : IDisposable
{
    private readonly object _gate = new();
    private PerformanceCounter[] _gpuCounters = Array.Empty<PerformanceCounter>();
    private HardwareProfile? _profile;
    private string _cpuClock = "Não disponível";
    private bool _staticRead, _gpuReadFailed, _disposed;

    public void SetProfile(HardwareProfile profile)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _profile = profile;
            if (!_staticRead) ReadStaticHardware();
        }
    }

    public HardwareTelemetrySnapshot Read(double? cpuUsage)
    {
        lock (_gate)
        {
            if (_disposed) return HardwareTelemetrySnapshot.Empty;
            if (!_staticRead) ReadStaticHardware();
            EnsureGpuCounters();
            var gpuUsage = ReadGpuUsage(out var available);
            var profile = _profile ?? HardwareProfile.Desconhecido;
            return new HardwareTelemetrySnapshot(profile.CpuName, _cpuClock, "Não exposta pelo Windows",
                cpuUsage is double cpu ? Math.Clamp(cpu, 0, 100) : null,
                profile.GpuName, "Não exposto pelo driver", "Não exposta pelo driver", gpuUsage, available);
        }
    }

    private void ReadStaticHardware()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT CurrentClockSpeed FROM Win32_Processor");
            using var collection = searcher.Get();
            foreach (ManagementObject item in collection)
            {
                using (item)
                {
                    if (item["CurrentClockSpeed"] is uint mhz && mhz > 0)
                    { _cpuClock = DisplayCulture.Format($"{mhz / 1000d:0.00} GHz"); break; }
                }
            }
        }
        catch { _cpuClock = "Não disponível pelo Windows"; }
        finally { _staticRead = true; }
    }

    private void EnsureGpuCounters()
    {
        if (_gpuReadFailed || _gpuCounters.Length > 0) return;
        try
        {
            var category = new PerformanceCounterCategory("GPU Engine");
            var instances = category.GetInstanceNames()
                .Where(x => x.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            _gpuCounters = instances.Select(CreateGpuCounter).Where(x => x is not null).Cast<PerformanceCounter>().ToArray();
            if (_gpuCounters.Length == 0) _gpuReadFailed = true;
        }
        catch { _gpuReadFailed = true; DisposeGpuCounters(); }
    }

    private static PerformanceCounter? CreateGpuCounter(string instance)
    {
        try
        {
            var counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", instance, readOnly: true);
            _ = counter.NextValue();
            return counter;
        }
        catch { return null; }
    }

    private double ReadGpuUsage(out bool available)
    {
        available = false;
        if (_gpuCounters.Length == 0) return 0;
        try
        {
            var value = _gpuCounters.Sum(x => Math.Max(0, x.NextValue()));
            available = true;
            return Math.Clamp(value, 0, 100);
        }
        catch { return 0; }
    }

    private void DisposeGpuCounters()
    {
        foreach (var counter in _gpuCounters) counter.Dispose();
        _gpuCounters = Array.Empty<PerformanceCounter>();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            DisposeGpuCounters();
        }
    }
}
