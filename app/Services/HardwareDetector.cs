using System.Management;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>
/// Hardware detectado, usado para habilitar ou bloquear controles específicos de fabricante.
/// </summary>
public sealed record HardwareProfile(
    string CpuName,
    string GpuName,
    bool IsAmdCpu,
    bool IsIntelCpu,
    bool IsNvidiaGpu,
    bool IsAmdGpu,
    bool IsIntelGpu,
    bool IsDedicatedGpu,
    long TotalPhysicalMemoryBytes)
{
    /// <summary>Perfil neutro devolvido quando a consulta WMI falha: tudo indisponível, nada é habilitado por engano.</summary>
    public static HardwareProfile Desconhecido { get; } =
        new("Processador não identificado", "GPU não identificada", false, false, false, false, false, false, 0);
}

/// <summary>
/// Identifica CPU e GPU. A consulta WMI (<c>Win32_VideoController</c>) é lenta o
/// suficiente para travar a janela, então roda sempre fora da thread de UI e o
/// resultado fica em cache pela vida do processo.
///
/// A decisão de GPU dedicada usa o nome do adaptador reportado pelo WMI: nomes de
/// gráficos integrados (Vega, "Graphics") não contam como dedicados.
/// </summary>
public sealed class HardwareDetector
{
    private HardwareProfile? _cache;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Descarta o cache para permitir uma nova consulta ao Windows.</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _cache = null;
        }
    }

    /// <summary>Detecta o hardware (com cache).</summary>
    public async Task<HardwareProfile> DetectAsync(CancellationToken cancellationToken = default)
    {
        if (_cache is not null) return _cache;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cache is not null) return _cache;
            _cache = await Task.Run(Detectar, cancellationToken).ConfigureAwait(false);
            return _cache;
        }
        finally { _gate.Release(); }
    }

    private static HardwareProfile Detectar()
    {
        try
        {
            var cpu = ConsultarPrimeiro("SELECT Name FROM Win32_Processor", "Name") ?? "Processador não identificado";
            var gpus = ConsultarTodos("SELECT Name, AdapterRAM FROM Win32_VideoController", "Name");

            // Prioriza a GPU dedicada quando há híbrido (notebook com Intel + NVIDIA).
            var gpu = gpus.FirstOrDefault(nome => EhFabricante(nome, "nvidia") || EhFabricante(nome, "amd") || EhFabricante(nome, "radeon"))
                      ?? gpus.FirstOrDefault()
                      ?? "GPU não identificada";

            var nvidia = EhFabricante(gpu, "nvidia");
            var amdGpu = EhFabricante(gpu, "amd") || EhFabricante(gpu, "radeon");
            var intelGpu = EhFabricante(gpu, "intel");

            var dedicada = nvidia
                           || (amdGpu && !gpu.Contains("Vega", StringComparison.OrdinalIgnoreCase) && !gpu.Contains("Graphics", StringComparison.OrdinalIgnoreCase));

            return new HardwareProfile(
                cpu.Trim(),
                gpu.Trim(),
                EhFabricante(cpu, "amd"),
                EhFabricante(cpu, "intel"),
                nvidia,
                amdGpu,
                intelGpu,
                dedicada,
                LerMemoriaTotal());
        }
        catch
        {
            return HardwareProfile.Desconhecido;
        }
    }

    private static bool EhFabricante(string? texto, string fabricante) =>
        texto is not null && texto.Contains(fabricante, StringComparison.OrdinalIgnoreCase);

    private static string? ConsultarPrimeiro(string consulta, string propriedade) =>
        ConsultarTodos(consulta, propriedade).FirstOrDefault();

    private static List<string> ConsultarTodos(string consulta, string propriedade)
    {
        var valores = new List<string>();
        try
        {
            using var pesquisa = new ManagementObjectSearcher(consulta);
            foreach (var item in pesquisa.Get())
            {
                using var objeto = (ManagementObject)item;
                if (objeto[propriedade] is string texto && !string.IsNullOrWhiteSpace(texto)) valores.Add(texto);
            }
        }
        catch { /* WMI indisponível: devolve lista vazia e o perfil vira Desconhecido */ }
        return valores;
    }

    private static long LerMemoriaTotal()
    {
        try
        {
            using var pesquisa = new ManagementObjectSearcher("SELECT Capacity FROM Win32_PhysicalMemory");
            long total = 0;
            foreach (var item in pesquisa.Get())
            {
                using var objeto = (ManagementObject)item;
                if (objeto["Capacity"] is ulong capacidade) total += (long)capacidade;
            }
            return total;
        }
        catch { return 0; }
    }
}
