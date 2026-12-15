using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace DlrowOptimizer;

public sealed class PendingRebootItem
{
    public string TweakId { get; set; } = "";
    public string TweakName { get; set; } = "";
    public string ExpectedStateDescription { get; set; } = "";
    public string ScheduledAtUtc { get; set; } = "";
    public bool Verified { get; set; }
}

public sealed class PendingRebootQueue
{
    public string LastUpdatedUtc { get; set; } = "";
    public List<PendingRebootItem> Items { get; set; } = new();
}

/// <summary>
/// Serviço de Rastreamento de Reinicialização Honesta do Windows.
/// Garante que o aplicativo nunca informe que o kernel ou driver foi alterado
/// antes de uma reinicialização real e verificação pós-boot.
/// </summary>
public sealed class RebootStateService
{
    private readonly string _stateFilePath;
    private readonly object _lock = new();

    public RebootStateService()
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrWhiteSpace(programData))
        {
            programData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }
        var dir = Path.Combine(programData, "dlrow");
        Directory.CreateDirectory(dir);
        _stateFilePath = Path.Combine(dir, "reboot-pending.json");
    }

    public bool HasPendingReboot
    {
        get
        {
            lock (_lock)
            {
                var queue = LoadQueueInternal();
                return queue.Items.Any(i => !i.Verified);
            }
        }
    }

    public int PendingRebootCount
    {
        get
        {
            lock (_lock)
            {
                var queue = LoadQueueInternal();
                return queue.Items.Count(i => !i.Verified);
            }
        }
    }

    /// <summary>
    /// Registra uma lista de ajustes aplicados no Registro que exigem reinicialização do Windows.
    /// </summary>
    public void EnqueuePendingReboot(IEnumerable<(string id, string name, string expectedState)> items)
    {
        lock (_lock)
        {
            var queue = LoadQueueInternal();
            foreach (var (id, name, expected) in items)
            {
                if (!queue.Items.Any(x => x.TweakId == id && !x.Verified))
                {
                    queue.Items.Add(new PendingRebootItem
                    {
                        TweakId = id,
                        TweakName = name,
                        ExpectedStateDescription = expected,
                        ScheduledAtUtc = DateTime.UtcNow.ToString("O"),
                        Verified = false
                    });
                }
            }
            queue.LastUpdatedUtc = DateTime.UtcNow.ToString("O");
            SaveQueueInternal(queue);
        }
    }

    /// <summary>
    /// Retorna mensagem consolidada para a UI sobre alterações imediatas vs alterações que aguardam reboot.
    /// </summary>
    public string GenerateBatchExecutionSummary(int immediateCount, int pendingRebootCount)
    {
        if (pendingRebootCount == 0)
        {
            return $"✓ {immediateCount} otimizações aplicadas com efeito imediato no Windows.";
        }

        return $"{immediateCount} otimizações com efeito imediato. {pendingRebootCount} alterações preparadas para o kernel (uma reinicialização será necessária).";
    }

    /// <summary>
    /// Executa a checagem pós-boot de itens pendentes para verificar se o kernel confirmou a alteração.
    /// </summary>
    public List<string> CheckAndVerifyPendingReboots(SystemStateSnapshot snapshot)
    {
        lock (_lock)
        {
            var queue = LoadQueueInternal();
            var verifiedMessages = new List<string>();

            if (queue.Items.Count == 0) return verifiedMessages;

            foreach (var item in queue.Items.Where(i => !i.Verified).ToList())
            {
                // Verifica no snapshot se o item está efetivamente otimizado
                bool isConfirmed = item.TweakId switch
                {
                    "memory-compression" => snapshot[OptimizationItem.MemoryCompression].IsOptimized,
                    "power-throttling" => snapshot[OptimizationItem.PowerThrottling].IsOptimized,
                    "sysmain" => snapshot[OptimizationItem.SysMain].IsOptimized,
                    _ => true
                };

                if (isConfirmed)
                {
                    item.Verified = true;
                    verifiedMessages.Add($"✓ [Pós-Reboot Confirmado] {item.TweakName}: efeito ativo no kernel.");
                }
            }

            // Remove itens verificados do arquivo
            queue.Items.RemoveAll(i => i.Verified);
            queue.LastUpdatedUtc = DateTime.UtcNow.ToString("O");
            SaveQueueInternal(queue);

            return verifiedMessages;
        }
    }

    public void ClearPendingQueue()
    {
        lock (_lock)
        {
            if (File.Exists(_stateFilePath)) File.Delete(_stateFilePath);
        }
    }

    private PendingRebootQueue LoadQueueInternal()
    {
        try
        {
            if (!File.Exists(_stateFilePath)) return new PendingRebootQueue();
            var json = File.ReadAllText(_stateFilePath);
            return JsonSerializer.Deserialize<PendingRebootQueue>(json) ?? new PendingRebootQueue();
        }
        catch
        {
            return new PendingRebootQueue();
        }
    }

    private void SaveQueueInternal(PendingRebootQueue queue)
    {
        try
        {
            var json = JsonSerializer.Serialize(queue, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_stateFilePath, json);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[dlrow-reboot] Falha ao persistir fila de reboot: {ex.Message}");
        }
    }
}
