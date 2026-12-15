using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;

namespace DlrowOptimizer;

/// <summary>
/// Informações da topologia do processador (Intel híbrido P/E cores, AMD 3D V-Cache).
/// </summary>
public sealed record CpuTopologyInfo(
    string ProcessorName,
    int TotalLogicalCores,
    int PhysicalCores,
    bool IsIntelHybrid,
    int PerformanceCores,
    int EfficiencyCores,
    bool IsAmd3DVcache,
    int PreferredCcdCores,
    long RecommendedGameAffinityMask,
    string AffinityDescription);

/// <summary>
/// Serviço de Afinitização Inteligente de CPU e Arquiteturas Híbridas.
/// Gerencia P-Cores vs E-Cores (Intel 12ª-14ª Geração) e Dual-CCD 3D V-Cache (AMD Ryzen 7000/9000X3D),
/// isolando Core 0/1 para interrupções do sistema e dedicando núcleos de alto desempenho aos jogos.
/// </summary>
public sealed class CpuTopologyService
{
    private static CpuTopologyInfo? _cachedTopology;

    /// <summary>
    /// Detecta e analisa a topologia do processador em tempo real.
    /// </summary>
    public static CpuTopologyInfo DetectTopology()
    {
        if (_cachedTopology != null) return _cachedTopology;

        string cpuName = "Processador Genérico";
        int logicalCores = Environment.ProcessorCount;
        int physicalCores = logicalCores;

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
            foreach (ManagementObject obj in searcher.Get())
            {
                cpuName = obj["Name"]?.ToString()?.Trim() ?? cpuName;
                if (int.TryParse(obj["NumberOfCores"]?.ToString(), out int cores))
                    physicalCores = cores;
                if (int.TryParse(obj["NumberOfLogicalProcessors"]?.ToString(), out int logical))
                    logicalCores = logical;
                break;
            }
        }
        catch { }

        bool isIntelHybrid = false;
        int pCores = physicalCores;
        int eCores = 0;

        // Detecção de Intel Híbrido (12ª, 13ª, 14ª Geração ou Core Ultra)
        if (cpuName.Contains("Intel", StringComparison.OrdinalIgnoreCase) &&
            (cpuName.Contains("12", StringComparison.OrdinalIgnoreCase) ||
             cpuName.Contains("13", StringComparison.OrdinalIgnoreCase) ||
             cpuName.Contains("14", StringComparison.OrdinalIgnoreCase) ||
             cpuName.Contains("Ultra", StringComparison.OrdinalIgnoreCase)))
        {
            // Em arquiteturas híbridas da Intel, logicalCores != physicalCores * 2
            // P-Cores possuem Hyper-Threading (2 threads por núcleo) e E-Cores possuem 1 thread.
            // Ex: i7-13700K = 8 P-Cores (16 threads) + 8 E-Cores (8 threads) = 16 físicos, 24 lógicos.
            // Fórmula: pCores = logicalCores - physicalCores; eCores = physicalCores - pCores;
            int calculatedP = logicalCores - physicalCores;
            int calculatedE = physicalCores - calculatedP;

            if (calculatedP > 0 && calculatedE > 0)
            {
                isIntelHybrid = true;
                pCores = calculatedP;
                eCores = calculatedE;
            }
        }

        // Detecção de AMD Dual-CCD com 3D V-Cache (Ryzen 9 7900X3D, 7950X3D, 9900X3D, 9950X3D)
        bool isAmd3DVcache = cpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase) &&
                             cpuName.Contains("X3D", StringComparison.OrdinalIgnoreCase) &&
                             (cpuName.Contains("7900", StringComparison.OrdinalIgnoreCase) ||
                              cpuName.Contains("7950", StringComparison.OrdinalIgnoreCase) ||
                              cpuName.Contains("9900", StringComparison.OrdinalIgnoreCase) ||
                              cpuName.Contains("9950", StringComparison.OrdinalIgnoreCase));

        int preferredCcdCores = isAmd3DVcache ? physicalCores / 2 : physicalCores;

        // Cálculo da Máscara de Afinidade Recomendada para Jogos Competitivos
        long mask = 0;
        string desc;

        if (isIntelHybrid)
        {
            // P-Cores ocupam os primeiros threads lógicos (pCores * 2).
            // Omitimos os threads dos E-Cores para eliminar framedrops e stuttering.
            // Opcionalmente, podemos isolar Core 0/1 (primeiros 2 threads) deixando para o driver gráfico/rede.
            int pThreads = pCores * 2;
            for (int i = 0; i < Math.Min(pThreads, 64); i++)
            {
                mask |= (1L << i);
            }
            desc = $"Intel Híbrido: Restrito aos {pCores} P-Cores ({pThreads} threads). {eCores} E-Cores ignorados para evitar stuttering.";
        }
        else if (isAmd3DVcache)
        {
            // AMD 3D V-Cache Dual CCD: O CCD 0 possui o cache 3D empilhado (primeiros N threads).
            // O CCD 1 possui clocks maiores mas latência de cache muito pior via Infinity Fabric.
            int vCacheThreads = preferredCcdCores * 2;
            for (int i = 0; i < Math.Min(vCacheThreads, 64); i++)
            {
                mask |= (1L << i);
            }
            desc = $"AMD Dual CCD: Travado no CCD 0 com 3D V-Cache ({preferredCcdCores} núcleos / {vCacheThreads} threads). Evita latência do Infinity Fabric.";
        }
        else
        {
            // CPUs tradicionais (ou 7800X3D de CCD único): se tiver 6+ núcleos, isola Core 0/1 para DPC de drivers
            if (logicalCores >= 8)
            {
                // Isola Core 0 (threads 0 e 1) para drivers de GPU e Rede; jogo roda nos núcleos 2 em diante
                for (int i = 2; i < Math.Min(logicalCores, 64); i++)
                {
                    mask |= (1L << i);
                }
                desc = $"Isolamento de IRQ: Core 0/1 reservado para interrupções de hardware (DPC/NIC); jogo alocado nos núcleos restantes.";
            }
            else
            {
                for (int i = 0; i < Math.Min(logicalCores, 64); i++)
                {
                    mask |= (1L << i);
                }
                desc = $"Todos os {logicalCores} núcleos lógicos alocados.";
            }
        }

        _cachedTopology = new CpuTopologyInfo(
            cpuName,
            logicalCores,
            physicalCores,
            isIntelHybrid,
            pCores,
            eCores,
            isAmd3DVcache,
            preferredCcdCores,
            mask,
            desc
        );

        return _cachedTopology;
    }

    /// <summary>
    /// Aplica a afinidade de alta performance calculada a um processo em execução.
    /// </summary>
    public static bool ApplyProcessAffinity(Process process, long affinityMask)
    {
        try
        {
            if (process.HasExited) return false;
            process.ProcessorAffinity = (IntPtr)affinityMask;
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Falha ao definir afinidade para {process.ProcessName}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Aplica afinidade recomendada para todos os processos que correspondam ao nome informado.
    /// </summary>
    public static int ApplyToProcessesByName(string processName, long affinityMask)
    {
        int count = 0;
        try
        {
            var processes = Process.GetProcessesByName(processName);
            foreach (var p in processes)
            {
                if (ApplyProcessAffinity(p, affinityMask))
                    count++;
            }
        }
        catch { }
        return count;
    }
}
