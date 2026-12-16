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
    /// <summary>Os motores 3D de cada processo; o curinga pega também os processos abertos depois.</summary>
    private const string GpuCounterPath = @"\GPU Engine(*engtype_3D)\Utilization Percentage";

    /// <summary>Espera antes de pedir de novo a consulta da placa de vídeo que o Windows recusou.</summary>
    private const long GpuQueryRetryMs = 60_000;

    private readonly object _gate = new();
    private PdhWildcardCounter? _gpuCounter;
    private long _gpuQueryRetryDue;
    private uint _gpuLastFailure;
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
    /// Soma o uso dos motores 3D de todos os processos numa coleta só por leitura, por mais processos
    /// que usem a placa. A primeira coleta, e a primeira de um processo novo, ainda não têm taxa: a
    /// leitura vale quando ao menos um motor tem valor.
    /// </summary>
    private double ReadGpuUsage(out bool available)
    {
        available = false;
        if (!EnsureGpuCounter()) return 0;
        var engines = _gpuCounter!.Collect(out var status);
        if (engines is null)
        {
            // A leitura roda a cada segundo: o registro anota a falha uma vez, não a cada leitura.
            if (status != _gpuLastFailure) Trace.WriteLine($"[dlrow] Leitura da placa de vídeo falhou: 0x{status:X8}");
            _gpuLastFailure = status;
            return 0;
        }
        _gpuLastFailure = 0;
        double value = 0;
        foreach (var engine in engines)
        {
            if (engine.Value is not double usage) continue;
            value += Math.Max(0, usage);
            available = true;
        }
        return available ? Math.Clamp(value, 0, 100) : 0;
    }

    /// <summary>Abre a consulta na primeira leitura; recusada, tenta de novo depois de um minuto.</summary>
    private bool EnsureGpuCounter()
    {
        if (_gpuCounter is not null) return true;
        var now = Environment.TickCount64;
        if (now < _gpuQueryRetryDue) return false;
        _gpuQueryRetryDue = now + GpuQueryRetryMs;
        _gpuCounter = PdhWildcardCounter.Open(GpuCounterPath, out var status);
        if (_gpuCounter is null) Trace.WriteLine($"[dlrow] O Windows recusou a consulta da placa de vídeo: 0x{status:X8}");
        return _gpuCounter is not null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _gpuCounter?.Dispose();
            _gpuCounter = null;
        }
    }
}
