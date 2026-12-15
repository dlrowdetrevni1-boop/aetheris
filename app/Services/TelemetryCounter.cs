using System.Diagnostics;

namespace DlrowOptimizer;

/// <summary>Abstração mínima para permitir testes determinísticos de falhas dos contadores.</summary>
public interface ITelemetryCounter : IDisposable
{
    float NextValue();
}

internal sealed class PerformanceTelemetryCounter : ITelemetryCounter
{
    private readonly PerformanceCounter _counter;

    public PerformanceTelemetryCounter(string category, string counter, string instance)
        => _counter = new PerformanceCounter(category, counter, instance, readOnly: true);

    public float NextValue() => _counter.NextValue();
    public void Dispose() => _counter.Dispose();
}
