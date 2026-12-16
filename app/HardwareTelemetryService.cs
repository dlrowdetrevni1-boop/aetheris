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
    /// <summary>Intervalo mínimo entre duas listagens dos contadores de GPU, que custam mais que a leitura.</summary>
    private const long GpuCounterRefreshMs = 10_000;

    private readonly object _gate = new();
    private readonly Dictionary<string, PerformanceCounter> _gpuCounters = new(StringComparer.OrdinalIgnoreCase);
    private long _gpuCountersRefreshDue;
    private HardwareProfile? _profile;
    private string _cpuClock = "Não disponível";
    private bool _staticRead, _disposed;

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

    /// <summary>
    /// Os contadores 3D do "GPU Engine" são por processo: um jogo aberto depois cria uma instância
    /// nova e a de um processo encerrado some. A lista é refeita no máximo a cada 10 s; os
    /// contadores que continuam valendo são mantidos, para a leitura não recomeçar do zero.
    /// </summary>
    private void EnsureGpuCounters()
    {
        var now = Environment.TickCount64;
        if (now < _gpuCountersRefreshDue) return;
        _gpuCountersRefreshDue = now + GpuCounterRefreshMs;
        try
        {
            var category = new PerformanceCounterCategory("GPU Engine");
            var instances = category.GetInstanceNames()
                .Where(x => x.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var gone in _gpuCounters.Keys.Where(x => !instances.Contains(x)).ToArray())
            {
                _gpuCounters[gone].Dispose();
                _gpuCounters.Remove(gone);
            }
            foreach (var instance in instances)
            {
                if (!_gpuCounters.ContainsKey(instance) && CreateGpuCounter(instance) is { } counter)
                    _gpuCounters[instance] = counter;
            }
        }
        catch { DisposeGpuCounters(); }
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

    /// <summary>
    /// Soma os contadores um a um. O de um processo que acabou de fechar falha sozinho e sai da
    /// lista; a leitura vale quando ao menos um contador respondeu.
    /// </summary>
    private double ReadGpuUsage(out bool available)
    {
        available = false;
        double value = 0;
        foreach (var (instance, counter) in _gpuCounters.ToArray())
        {
            try
            {
                value += Math.Max(0, counter.NextValue());
                available = true;
            }
            catch
            {
                counter.Dispose();
                _gpuCounters.Remove(instance);
            }
        }
        return available ? Math.Clamp(value, 0, 100) : 0;
    }

    private void DisposeGpuCounters()
    {
        foreach (var counter in _gpuCounters.Values) counter.Dispose();
        _gpuCounters.Clear();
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
