using System.Diagnostics;
using System.IO;

namespace DlrowOptimizer;

/// <summary>Valores nulos representam métricas indisponíveis, nunca zero presumido.</summary>
public sealed record TelemetrySnapshot(
    double? CpuUsage,
    double? DiskActiveTime,
    double? DiskStorageUsage,
    double? DiskReadWriteMBps);

/// <summary>Leitura não invasiva de CPU e disco. Falhas são representadas como null.</summary>
public sealed class SystemTelemetryService : IDisposable
{
    private readonly object _gate = new();
    private readonly Func<string, string, string, ITelemetryCounter?> _counterFactory;
    private ITelemetryCounter? _cpuCounter;
    private ITelemetryCounter? _diskTimeCounter;
    private ITelemetryCounter? _diskReadCounter;
    private ITelemetryCounter? _diskWriteCounter;
    private bool _countersReady;
    private bool _cpuCounterFailed;
    private bool _disposed;
    private TimeSpan _lastProcessorTime;
    private bool _hasCpuFallbackSample;
    private DateTime _lastSample = DateTime.UtcNow;

    public SystemTelemetryService()
        : this((category, counter, instance) => new PerformanceTelemetryCounter(category, counter, instance)) { }

    /// <summary>Construtor injetável destinado a testes de falha dos contadores.</summary>
    public SystemTelemetryService(Func<string, string, string, ITelemetryCounter?> counterFactory)
        => _counterFactory = counterFactory ?? throw new ArgumentNullException(nameof(counterFactory));

    public TelemetrySnapshot Read()
    {
        EnsureCounters();
        var cpu = ReadCpu();
        var (active, throughput) = ReadDisk();
        return new TelemetrySnapshot(cpu, active, ReadStorageUsage(), throughput);
    }

    private void EnsureCounters()
    {
        if (_countersReady || _disposed) return;
        lock (_gate)
        {
            if (_countersReady || _disposed) return;
            try
            {
                _cpuCounter = TryCreateCounter("Processor Information", "% Processor Utility", "_Total");
                if (_cpuCounter is null)
                    _cpuCounter = TryCreateCounter("Processor", "% Processor Time", "_Total");
                _diskTimeCounter = TryCreateCounter("PhysicalDisk", "% Disk Time", "_Total");
                _diskReadCounter = TryCreateCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total");
                _diskWriteCounter = TryCreateCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total");
                _cpuCounterFailed = _cpuCounter is null;
            }
            finally { _countersReady = true; }
        }
    }

    private ITelemetryCounter? TryCreateCounter(string category, string counter, string instance)
    {
        try
        {
            var result = _counterFactory(category, counter, instance);
            if (result is null) return null;
            _ = result.NextValue();
            return result;
        }
        catch { return null; }
    }

    private double? ReadCpu()
    {
        if (_cpuCounter is not null)
        {
            try { return Math.Clamp(_cpuCounter.NextValue(), 0, 100); }
            catch { _cpuCounterFailed = true; }
        }
        return _cpuCounterFailed ? ReadCpuFallback() : null;
    }

    private double? ReadCpuFallback()
    {
        try
        {
            var total = TimeSpan.Zero;
            foreach (var process in Process.GetProcesses())
            {
                try { total += process.TotalProcessorTime; }
                catch { }
                finally { process.Dispose(); }
            }

            var now = DateTime.UtcNow;
            var elapsedMs = (now - _lastSample).TotalMilliseconds;
            var busyMs = (total - _lastProcessorTime).TotalMilliseconds;
            _lastSample = now;
            _lastProcessorTime = total;
            if (!_hasCpuFallbackSample) { _hasCpuFallbackSample = true; return null; }
            if (elapsedMs <= 0 || busyMs < 0) return null;
            return Math.Clamp(busyMs / (elapsedMs * Environment.ProcessorCount) * 100.0, 0, 100);
        }
        catch { return null; }
    }

    private (double? ActivePercent, double? ThroughputMBps) ReadDisk()
    {
        double? active = null;
        double? throughput = null;
        try
        {
            if (_diskTimeCounter is not null)
                active = Math.Clamp(_diskTimeCounter.NextValue(), 0, 100);
        }
        catch { }

        try
        {
            if (_diskReadCounter is not null && _diskWriteCounter is not null)
            {
                var read = _diskReadCounter.NextValue();
                var write = _diskWriteCounter.NextValue();
                throughput = Math.Max(0, read + write) / 1024d / 1024d;
            }
        }
        catch { }
        return (active, throughput);
    }

    private static double? ReadStorageUsage()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            var drive = DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady && d.Name.Equals(root, StringComparison.OrdinalIgnoreCase));
            if (drive is null || drive.TotalSize <= 0) return null;
            return Math.Clamp((drive.TotalSize - drive.AvailableFreeSpace) * 100.0 / drive.TotalSize, 0, 100);
        }
        catch { return null; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_gate)
        {
            _cpuCounter?.Dispose();
            _diskTimeCounter?.Dispose();
            _diskReadCounter?.Dispose();
            _diskWriteCounter?.Dispose();
        }
    }
}
