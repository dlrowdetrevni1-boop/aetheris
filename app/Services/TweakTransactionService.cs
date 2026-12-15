using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DlrowOptimizer;

public enum TweakExecutionStatus
{
    NotApplied,
    ActiveImmediate,
    RequiresReboot,
    RequiresAdapterRestart,
    RequiresDriverRestart,
    Failed,
    Reverted
}

public sealed record TweakMetadata(
    string Id,
    string Name,
    string Description,
    bool RequiresReboot,
    bool RequiresAdapterRestart,
    bool RequiresServiceRestart,
    string TargetSubsystem,
    string RequiredFeature = "optimization.standard"
);

public sealed record TweakExecutionResult(
    string TweakId,
    bool WriteSucceeded,
    bool ActiveNow,
    bool RequiresReboot,
    TweakExecutionStatus Status,
    string StatusMessage,
    string? Detail = null,
    string? OperationId = null
);

public sealed class PriorRegistryEntry
{
    public string RootKey { get; set; } = "HKLM";
    public string SubKey { get; set; } = "";
    public string ValueName { get; set; } = "";
    public bool Existed { get; set; }
    public string? ValueKind { get; set; }
    public string? ValueData { get; set; }
}

public sealed class PriorServiceEntry
{
    public string ServiceName { get; set; } = "";
    public string StartType { get; set; } = "auto";
    public string Status { get; set; } = "Running";
}

public sealed class TransactionManifest
{
    public string OperationId { get; set; } = "";
    public string CreatedAtUtc { get; set; } = "";
    public string AppVersion { get; set; } = "1.5.3";
    public string MachineName { get; set; } = "";
    public List<string> TweakIds { get; set; } = new();
    public List<PriorRegistryEntry> RegistryEntries { get; set; } = new();
    public List<PriorServiceEntry> ServiceEntries { get; set; } = new();
    public bool BackupValidated { get; set; }
    public bool ExecutionCompleted { get; set; }
}

/// <summary>
/// Gerenciador de Transações Locais e Rollback do Aetheris.
/// Garante que NENHUMA alteração seja feita antes da validação estrita de backup local em disco,
/// sem qualquer dependência do VSS (Checkpoint-Computer).
/// </summary>
public sealed class TweakTransactionService
{
    private readonly string _backupBaseDir;

    public TweakTransactionService(string? backupBaseDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(backupBaseDirectory))
        {
            // Explicit paths are intended for isolated integration tests and recovery tooling.
            // Production callers keep the existing shared backup location.
            _backupBaseDir = Path.GetFullPath(backupBaseDirectory);
        }
        else
        {
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(programData))
            {
                programData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }
            _backupBaseDir = Path.Combine(programData, "Aetheris", "backups");
            var legacyDir = Path.Combine(programData, "dlrow", "backups");
            if (Directory.Exists(legacyDir) && !Directory.Exists(_backupBaseDir))
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_backupBaseDir)!);
                    Directory.Move(legacyDir, _backupBaseDir);
                }
                catch { }
            }
        }

        Directory.CreateDirectory(_backupBaseDir);
    }

    /// <summary>
    /// Cria e valida um snapshot de backup local completo para os itens a serem alterados.
    /// Se a gravação ou validação falhar, a transação é abortada antes de tocar no Registro.
    /// </summary>
    public async Task<(bool Success, string OperationId, string ErrorMessage)> CreateValidatedBackupAsync(
        List<string> tweakIds,
        List<(RegistryKey root, string subKey, string valueName)> registryTargets,
        List<string> serviceTargets)
    {
        var opId = $"TX-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..28];
        var opDir = Path.Combine(_backupBaseDir, opId);

        try
        {
            Directory.CreateDirectory(opDir);

            // 1. Coleta do estado anterior das chaves de Registro
            var regEntries = new List<PriorRegistryEntry>();
            var regFileBuilder = new StringBuilder();
            regFileBuilder.AppendLine("Windows Registry Editor Version 5.00");
            regFileBuilder.AppendLine($"; Aetheris Local Rollback Snapshot: {opId}");
            regFileBuilder.AppendLine();

            foreach (var (root, subKey, valueName) in registryTargets)
            {
                var entry = new PriorRegistryEntry
                {
                    RootKey = DescribeRoot(root),
                    SubKey = subKey,
                    ValueName = valueName
                };

                using var key = root.OpenSubKey(subKey);
                if (key == null || key.GetValue(valueName) == null)
                {
                    entry.Existed = false;
                    // No .reg de rollback, exclusão de valor é representada por '-'
                    regFileBuilder.AppendLine($"[{entry.RootKey}\\{subKey}]");
                    regFileBuilder.AppendLine($"\"{valueName}\"=-");
                    regFileBuilder.AppendLine();
                }
                else
                {
                    entry.Existed = true;
                    var kind = key.GetValueKind(valueName);
                    entry.ValueKind = kind.ToString();
                    var rawVal = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    entry.ValueData = kind switch
                    {
                        RegistryValueKind.DWord => Convert.ToInt32(rawVal, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                        RegistryValueKind.QWord => Convert.ToInt64(rawVal, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                        RegistryValueKind.String or RegistryValueKind.ExpandString => rawVal as string ?? string.Empty,
                        RegistryValueKind.MultiString => JsonSerializer.Serialize(rawVal as string[] ?? Array.Empty<string>()),
                        RegistryValueKind.Binary => Convert.ToBase64String(rawVal as byte[] ?? Array.Empty<byte>()),
                        _ => throw new NotSupportedException($"Tipo de Registro não suportado para rollback: {kind}.")
                    };

                    regFileBuilder.AppendLine($"[{entry.RootKey}\\{subKey}]");
                    if (kind == RegistryValueKind.DWord && rawVal is int intVal)
                    {
                        regFileBuilder.AppendLine($"\"{valueName}\"=dword:{intVal:x8}");
                    }
                    else if (kind == RegistryValueKind.QWord && rawVal is long longVal)
                    {
                        regFileBuilder.AppendLine($"\"{valueName}\"=hex(b):{FormatHexBytes(BitConverter.GetBytes(longVal))}");
                    }
                    else if (kind == RegistryValueKind.String)
                    {
                        regFileBuilder.AppendLine($"\"{valueName}\"=\"{entry.ValueData.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"");
                    }
                    else if (kind == RegistryValueKind.ExpandString)
                    {
                        regFileBuilder.AppendLine($"\"{valueName}\"=hex(2):{FormatHexBytes(Encoding.Unicode.GetBytes(entry.ValueData + "\0"))}");
                    }
                    else if (kind == RegistryValueKind.MultiString && rawVal is string[] multi)
                    {
                        regFileBuilder.AppendLine($"\"{valueName}\"=hex(7):{FormatHexBytes(Encoding.Unicode.GetBytes(string.Join("\0", multi) + "\0\0"))}");
                    }
                    else if (kind == RegistryValueKind.Binary && rawVal is byte[] binary)
                    {
                        regFileBuilder.AppendLine($"\"{valueName}\"=hex:{FormatHexBytes(binary)}");
                    }
                    regFileBuilder.AppendLine();
                }
                regEntries.Add(entry);
            }

            // 2. Coleta de estado anterior de serviços
            var serviceEntries = new List<PriorServiceEntry>();
            foreach (var svc in serviceTargets)
            {
                var entry = new PriorServiceEntry { ServiceName = svc };
                try
                {
                    using var svcKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{svc}");
                    if (svcKey != null)
                    {
                        var start = svcKey.GetValue("Start");
                        entry.StartType = start switch
                        {
                            2 => "auto",
                            3 => "demand",
                            4 => "disabled",
                            _ => "auto"
                        };
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"[Aetheris-backup] Falha ao coletar estado prévio do serviço {svc}: {ex.Message}");
                }
                serviceEntries.Add(entry);
            }

            // 3. Gravação de arquivos da transação
            var manifest = new TransactionManifest
            {
                OperationId = opId,
                CreatedAtUtc = DateTime.UtcNow.ToString("O"),
                MachineName = Environment.MachineName,
                TweakIds = tweakIds,
                RegistryEntries = regEntries,
                ServiceEntries = serviceEntries,
                BackupValidated = false,
                ExecutionCompleted = false
            };

            var manifestPath = Path.Combine(opDir, "manifest.json");
            var regBackupPath = Path.Combine(opDir, "rollback.reg");
            var scriptBackupPath = Path.Combine(opDir, "rollback.ps1");

            await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            await File.WriteAllTextAsync(regBackupPath, regFileBuilder.ToString(), Encoding.Unicode);

            // Script autônomo PowerShell de rollback caso o usuário queira restaurar fora do app
            var ps1Script = new StringBuilder();
            ps1Script.AppendLine("# Aetheris - Script Autônomo de Rollback");
            ps1Script.AppendLine($"reg import \"{regBackupPath}\"");
            foreach (var svc in serviceEntries)
            {
                ps1Script.AppendLine($"sc.exe config \"{svc.ServiceName}\" start= {svc.StartType}");
            }
            await File.WriteAllTextAsync(scriptBackupPath, ps1Script.ToString(), Encoding.UTF8);

            // 4. VALIDAÇÃO ESTRITA DO BACKUP
            if (!File.Exists(manifestPath) || new FileInfo(manifestPath).Length < 20 ||
                !File.Exists(regBackupPath) || new FileInfo(regBackupPath).Length < 20)
            {
                Directory.Delete(opDir, true);
                return (false, string.Empty, "Falha de integridade: os arquivos de backup não puderam ser validados no disco.");
            }

            manifest.BackupValidated = true;
            await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));

            return (true, opId, string.Empty);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[dlrow-backup] Erro ao criar backup: {ex.Message}");
            try { if (Directory.Exists(opDir)) Directory.Delete(opDir, true); } catch { }
            return (false, string.Empty, $"Não foi possível criar o backup de segurança: {ex.Message}");
        }
    }

    /// <summary>
    /// Restaura com segurança um snapshot transacional específico.
    /// Para valores que não existiam originalmente, eles são deletados em vez de receber valor nulo.
    /// </summary>
    public async Task<(bool Success, string Message)> RollbackTransactionAsync(string operationId)
    {
        // Only accept IDs generated by this service. This prevents path traversal through
        // a caller-supplied operationId before any manifest is opened.
        if (string.IsNullOrWhiteSpace(operationId) ||
            !Regex.IsMatch(operationId, @"\ATX-\d{8}-\d{6}-[0-9a-f]{9}\z", RegexOptions.IgnoreCase))
            return (false, "Identificador de transação inválido.");

        var opDir = Path.Combine(_backupBaseDir, operationId);
        var manifestPath = Path.Combine(opDir, "manifest.json");

        if (!File.Exists(manifestPath))
        {
            return (false, $"Snapshot de transação '{operationId}' não encontrado.");
        }

        try
        {
            var manifest = JsonSerializer.Deserialize<TransactionManifest>(await File.ReadAllTextAsync(manifestPath));
            if (manifest == null) return (false, "Manifesto corrompido.");

            // 1. Rollback de Registro. Never report success when a value could not be restored.
            foreach (var entry in manifest.RegistryEntries)
            {
                var root = ResolveRoot(entry.RootKey);
                RegistryWriteResult restore;
                if (!entry.Existed)
                {
                    // Values absent before the tweak must be deleted again.
                    restore = RegistryService.DeleteValue(root, entry.SubKey, entry.ValueName);
                }
                else if (!Enum.TryParse<RegistryValueKind>(entry.ValueKind, out var kind) || entry.ValueData is null)
                {
                    return (false, $"Snapshot inválido para {entry.SubKey}\\{entry.ValueName}: tipo ou dado ausente.");
                }
                else
                {
                    object? originalValue;
                    try
                    {
                        originalValue = kind switch
                        {
                            RegistryValueKind.DWord => int.Parse(entry.ValueData, CultureInfo.InvariantCulture),
                            RegistryValueKind.QWord => long.Parse(entry.ValueData, CultureInfo.InvariantCulture),
                            RegistryValueKind.String or RegistryValueKind.ExpandString => entry.ValueData,
                            RegistryValueKind.MultiString => JsonSerializer.Deserialize<string[]>(entry.ValueData) ?? Array.Empty<string>(),
                            RegistryValueKind.Binary => Convert.FromBase64String(entry.ValueData),
                            _ => throw new NotSupportedException($"Tipo de Registro não suportado: {kind}.")
                        };
                    }
                    catch (Exception ex)
                    {
                        return (false, $"Snapshot inválido para {entry.SubKey}\\{entry.ValueName}: {ex.Message}");
                    }

                    restore = RegistryService.RestoreRawValue(root, entry.SubKey, entry.ValueName, originalValue, kind);
                }

                if (!restore.Success)
                    return (false, $"Rollback parcial: não foi possível restaurar {entry.SubKey}\\{entry.ValueName}. {restore.Message}");
            }

            // 2. Rollback de Serviços
            foreach (var svc in manifest.ServiceEntries)
            {
                var serviceRestore = await ProcessRunner.RunCommandAsync(
                    "sc.exe", $"config \"{svc.ServiceName}\" start= {svc.StartType}",
                    elevated: true, timeoutMs: 15000);
                if (!serviceRestore.Success)
                    return (false, $"Rollback parcial: não foi possível restaurar a configuração do serviço {svc.ServiceName}. {serviceRestore.FriendlyMessage}");
            }

            return (true, $"Rollback da transação '{operationId}' concluído com sucesso. Todos os valores anteriores foram restaurados.");
        }
        catch (Exception ex)
        {
            return (false, $"Erro durante o rollback: {ex.Message}");
        }
    }

    public List<string> ListAvailableBackups()
    {
        if (!Directory.Exists(_backupBaseDir)) return new();
        return Directory.GetDirectories(_backupBaseDir)
            .Select(Path.GetFileName)
            .Where(f => !string.IsNullOrEmpty(f) && f.StartsWith("TX-"))
            .OrderByDescending(f => f)
            .ToList()!;
    }

    private static string FormatHexBytes(byte[] bytes) =>
        string.Join(",", bytes.Select(value => value.ToString("x2", CultureInfo.InvariantCulture)));

    private static string DescribeRoot(RegistryKey root) => root.Name switch
    {
        "HKEY_LOCAL_MACHINE" => "HKLM",
        "HKEY_CURRENT_USER" => "HKCU",
        _ => "HKLM"
    };

    private static RegistryKey ResolveRoot(string root) => root switch
    {
        "HKCU" => Registry.CurrentUser,
        _ => Registry.LocalMachine
    };
}
