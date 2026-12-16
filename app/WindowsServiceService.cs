using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace DlrowOptimizer;

public sealed record WindowsServiceActionResult(bool Success, string Message, string Detail = "");

/// <summary>
/// Lista serviços por Win32_Service e usa sc.exe config para alterar apenas o tipo
/// de inicialização. O estado anterior é guardado para restauração posterior.
/// </summary>
public sealed class WindowsServiceService
{
    private static string BackupPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlrowOptimizer",
        "service-startup-backup.json");

    public Task<IReadOnlyList<WindowsServiceItem>> ReadAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Read(cancellationToken), cancellationToken);

    public async Task<WindowsServiceActionResult> SetEnabledAsync(WindowsServiceItem item, bool enabled, CancellationToken cancellationToken = default)
    {
        if (!item.CanManage || SystemSafeguard.IsProtectedService(item.ServiceName) || SystemSafeguard.IsProtectedService(item.Name))
            return new(false, $"O serviço {item.Name} é protegido para evitar instabilidade do Windows.");
        if (!enabled && SystemSafeguard.IsNeverDisableService(item.ServiceName))
            return new(false, $"O serviço {item.Name} é protegido pelo Aetheris e não será desativado. Nenhuma alteração foi feita.");

        try { ProcessRunner.EnsureAdministrator(); }
        catch (Exception exception) { return new(false, "Alterar serviços exige Administrador.", exception.Message); }

        cancellationToken.ThrowIfCancellationRequested();
        var backup = ReadBackup();
        if (!enabled)
        {
            var currentMode = NormalizeStartMode(item.StartupType);
            if (!backup.ContainsKey(item.ServiceName))
            {
                backup[item.ServiceName] = currentMode;
                if (!SaveBackup(backup)) return new(false, "Não foi possível criar o backup do serviço antes da alteração.");
            }
            var result = await ConfigureAsync(item.ServiceName, "disabled", cancellationToken).ConfigureAwait(false);
            if (!result.Success)
            {
                backup.Remove(item.ServiceName);
                SaveBackup(backup);
            }
            return result.Success
                ? new(true, $"{item.Name} não inicia mais com o Windows.", "Se estiver em execução, continua até o próximo reinício.")
                : result;
        }

        var restoreMode = backup.TryGetValue(item.ServiceName, out var savedMode) ? savedMode : "demand";
        var restored = await ConfigureAsync(item.ServiceName, restoreMode, cancellationToken).ConfigureAwait(false);
        if (restored.Success)
        {
            backup.Remove(item.ServiceName);
            SaveBackup(backup);
            return new(true, $"{item.Name} voltou ao modo {DescribeStartMode(restoreMode)}.");
        }
        return restored;
    }

    private static IReadOnlyList<WindowsServiceItem> Read(CancellationToken cancellationToken)
    {
        var script = "Get-CimInstance Win32_Service | Select-Object Name,DisplayName,StartMode,State,StartName | ConvertTo-Json -Compress";
        var result = ProcessRunner.RunPowerShell(script, elevated: false, timeoutMs: 60000);
        if (!result.Success)
            throw new InvalidOperationException($"Não foi possível consultar os serviços do Windows: {Describe(result)}");
        if (string.IsNullOrWhiteSpace(result.Output))
            throw new InvalidOperationException("A consulta dos serviços terminou sem retornar dados; a lista não será apresentada como vazia.");

        try
        {
            using var document = JsonDocument.Parse(result.Output);
            var elements = document.RootElement.ValueKind == JsonValueKind.Array
                ? document.RootElement.EnumerateArray().ToList()
                : new List<JsonElement> { document.RootElement };
            var items = new List<WindowsServiceItem>(elements.Count);
            foreach (var element in elements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var serviceName = GetString(element, "Name");
                var displayName = GetString(element, "DisplayName");
                if (string.IsNullOrWhiteSpace(serviceName) || string.IsNullOrWhiteSpace(displayName)) continue;
                var startMode = GetString(element, "StartMode");
                var state = GetString(element, "State");
                var protectedService = SystemSafeguard.IsProtectedService(serviceName) || SystemSafeguard.IsProtectedService(displayName);
                var enabled = !string.Equals(startMode, "Disabled", StringComparison.OrdinalIgnoreCase);
                items.Add(new WindowsServiceItem
                {
                    Id = $"service:{serviceName}",
                    Name = displayName,
                    ServiceName = serviceName,
                    StartupType = startMode,
                    ServiceState = state,
                    Detail = GetString(element, "StartName"),
                    Status = state,
                    Enabled = enabled,
                    CanManage = !protectedService,
                    RequiresAdministrator = true,
                    IsSelected = false
                });
            }
            return items.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] WindowsServiceService: JSON de serviços inválido: {exception.Message}");
            throw new InvalidOperationException("A consulta de serviços retornou dados inválidos; a lista não será apresentada como vazia.", exception);
        }
    }

    /// <summary>
    /// Tipo de inicialização que o Windows tem gravado para o serviço, no vocabulário do Win32_Service
    /// (Auto, Manual, Disabled, Boot, System). Null quando o serviço não existe ou o valor não pôde ser lido.
    /// </summary>
    public static string? ReadStartMode(string serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName) || serviceName.Contains('\\')) return null;
        var start = RegistryService.ReadDword(Registry.LocalMachine, $@"SYSTEM\CurrentControlSet\Services\{serviceName}", "Start");
        return start switch
        {
            0 => "Boot",
            1 => "System",
            2 => "Auto",
            3 => "Manual",
            4 => "Disabled",
            _ => null
        };
    }

    private static string DescribeStartMode(string mode) => mode switch
    {
        "auto" => "automático",
        "demand" => "manual",
        "disabled" => "desativado",
        _ => "de sistema"
    };

    private static async Task<WindowsServiceActionResult> ConfigureAsync(string serviceName, string startMode, CancellationToken cancellationToken)
    {
        if (SystemSafeguard.IsProtectedService(serviceName))
            return new(false, $"{serviceName}: operação bloqueada por segurança; serviço essencial do Windows.");

        // Caminho rápido nativo Win32 (Advapi32): execução instantânea em kernel, zero spawn de processo
        uint nativeStartType = startMode.ToLowerInvariant() switch
        {
            "disabled" => NativeWin32.SERVICE_DISABLED,
            "demand" => NativeWin32.SERVICE_DEMAND_START,
            "auto" => NativeWin32.SERVICE_AUTO_START,
            _ => NativeWin32.SERVICE_DEMAND_START
        };

        var (nativeSuccess, nativeMsg) = NativeWin32.SetServiceStartupTypeNative(serviceName, nativeStartType);
        if (nativeSuccess)
        {
            return new(true, $"{serviceName}: configuração aplicada instantaneamente via API nativa Win32.", nativeMsg);
        }

        // Fallback seguro para sc.exe
        var result = await ProcessRunner.RunCommandAsync(
            "sc.exe",
            new[] { "config", serviceName, "start=", startMode },
            elevated: true,
            timeoutMs: 30000,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!result.Success)
            return new(false, $"{serviceName}: o Windows recusou a alteração.", Describe(result));
        return new(true, $"{serviceName}: configuração aplicada.", Describe(result));
    }

    private static Dictionary<string, string> ReadBackup()
    {
        try
        {
            if (!File.Exists(BackupPath)) return new(StringComparer.OrdinalIgnoreCase);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(BackupPath))
                   ?? new(StringComparer.OrdinalIgnoreCase);
        }
        catch { return new(StringComparer.OrdinalIgnoreCase); }
    }

    private static bool SaveBackup(Dictionary<string, string> backup)
    {
        try
        {
            var folder = Path.GetDirectoryName(BackupPath)!;
            Directory.CreateDirectory(folder);
            var temporary = BackupPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, BackupPath, overwrite: true);
            return true;
        }
        catch { return false; }
    }

    private static string NormalizeStartMode(string? mode) => mode?.ToLowerInvariant() switch
    {
        "auto" => "auto",
        "automatic" => "auto",
        "manual" => "demand",
        "demand" => "demand",
        "disabled" => "disabled",
        "boot" => "boot",
        "system" => "system",
        _ => "demand"
    };

    private static string GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.ToString()
            : string.Empty;

    private static string Describe(ProcessRunResult result) =>
        string.Join(" ", new[] { result.Failure, result.Error, result.Output }.Where(value => !string.IsNullOrWhiteSpace(value))).Trim();
}
