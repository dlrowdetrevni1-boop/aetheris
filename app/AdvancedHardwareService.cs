using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>Estado dos ajustes avançados de hardware.</summary>
public sealed record AdvancedHardwareState(
    bool Mmcss,
    bool DisableBackgroundApps,
    bool UltimatePerformance,
    bool GamePriority,
    bool PowerThrottlingOff,
    bool Hags);

/// <summary>Resultado de um ajuste avançado de hardware.</summary>
public sealed record AdvancedHardwareActionResult(bool Success, string Message);

/// <summary>Aplica e consulta ajustes avançados de hardware.</summary>
public sealed class AdvancedHardwareService
{
    private static readonly string PowerPlanBackupPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlrowOptimizer",
        "advanced-power-plan-backup.txt");

    private static readonly string ManagedUltimatePlanPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlrowOptimizer",
        "managed-ultimate-power-plan.txt");

    /// <summary>Lê o estado atual dos ajustes avançados.</summary>
    public Task<AdvancedHardwareState> ReadAsync() => Task.Run(Read);

    /// <summary>Aplica ou restaura o ajuste identificado.</summary>
    public Task<AdvancedHardwareActionResult> ApplyAsync(string id, bool enabled) => Task.Run(() => Apply(id, enabled));

    private static AdvancedHardwareState Read()
    {
        var mmcss = RegistryService.ReadDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness") == 0;
        var background = RegistryService.ReadDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled") == 1;
        var priority = RegistryService.ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation") == 38;
        var power = RegistryService.ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff") == 1;
        var hags = RegistryService.ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode") == 2;
        // O nome "Desempenho Máximo" é ambíguo no Windows localizado e pode ser um plano customizado.
        // Identificamos o plano oficial pelo GUID ou pelo GUID que o próprio Aetheris criou.
        var activeScheme = ProcessRunner.RunCommand("powercfg.exe", "/getactivescheme", timeoutMs: 3000).Combined;
        var activeGuid = ExtractSchemeGuid(activeScheme);
        var managedGuid = ReadManagedUltimateGuid();
        var ultimate = activeGuid?.Equals("e9a42b02-d5df-448d-aa00-03f14749eb61", StringComparison.OrdinalIgnoreCase) == true
            || (!string.IsNullOrWhiteSpace(managedGuid) && activeGuid?.Equals(managedGuid, StringComparison.OrdinalIgnoreCase) == true)
            || activeScheme.Contains("Ultimate Performance", StringComparison.OrdinalIgnoreCase);

        return new AdvancedHardwareState(mmcss, background, ultimate, priority, power, hags);
    }

    private static AdvancedHardwareActionResult Apply(string id, bool enabled)
    {
        try
        {
            var current = id switch
            {
                "Mmcss" => RegistryService.ReadDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness"),
                "DisableBackgroundApps" => RegistryService.ReadDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled"),
                "GamePriority" => RegistryService.ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation"),
                "PowerThrottling" => RegistryService.ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff"),
                "Hags" => RegistryService.ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode"),
                _ => null
            };
            var expected = id switch
            {
                "Mmcss" => enabled ? 0u : 20u,
                "DisableBackgroundApps" => enabled ? 1u : 0u,
                "GamePriority" => enabled ? 38u : 2u,
                "PowerThrottling" => enabled ? 1u : 0u,
                "Hags" => enabled ? 2u : 1u,
                _ => uint.MaxValue
            };
            if (current.HasValue && current.Value == expected)
                return new(true, $"{id}: o Windows já está neste estado; nenhuma gravação redundante foi feita.");

            return id switch
            {
                "Mmcss" => SetDword(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile",
                    "SystemResponsiveness",
                    enabled ? 0 : 20,
                    "MMCSS SystemResponsiveness atualizado."),
                "DisableBackgroundApps" => SetDword(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications",
                    "GlobalUserDisabled",
                    enabled ? 1 : 0,
                    "Execução de apps em segundo plano atualizada."),
                "GamePriority" => SetDword(
                    @"SYSTEM\CurrentControlSet\Control\PriorityControl",
                    "Win32PrioritySeparation",
                    enabled ? 38 : 2,
                    "Win32PrioritySeparation atualizado."),
                "PowerThrottling" => SetDword(
                    @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling",
                    "PowerThrottlingOff",
                    enabled ? 1 : 0,
                    "Power Throttling atualizado."),
                "Hags" => SetDword(
                    @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers",
                    "HwSchMode",
                    enabled ? 2 : 1,
                    "HAGS atualizado; o Windows pode exigir reinicialização."),
                "UltimatePerformance" => SetUltimate(enabled),
                "CStates" => new(false, "C-States dependem do firmware/BIOS e não foram forçados por chave de driver."),
                _ => new(false, "Ajuste avançado não reconhecido.")
            };
        }
        catch (UnauthorizedAccessException)
        {
            return new(false, "Permissão negada. O aplicativo precisa estar elevado para alterar HKLM.");
        }
        catch (Exception exception)
        {
            return new(false, exception.Message);
        }
    }

    private static AdvancedHardwareActionResult SetUltimate(bool enabled)
    {
        const string ultimateGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
        var activeOutput = ProcessRunner.RunCommand("powercfg.exe", "/getactivescheme", timeoutMs: 3000);
        if (!activeOutput.Success)
            return new(false, activeOutput.FriendlyMessage);

        var activeGuid = ExtractSchemeGuid(activeOutput.Combined);
        var managedGuid = ReadManagedUltimateGuid();
        var isUltimate = activeGuid?.Equals(ultimateGuid, StringComparison.OrdinalIgnoreCase) == true
            || (!string.IsNullOrWhiteSpace(managedGuid) && activeGuid?.Equals(managedGuid, StringComparison.OrdinalIgnoreCase) == true)
            || activeOutput.Combined.Contains("Ultimate Performance", StringComparison.OrdinalIgnoreCase);

        if (enabled && isUltimate)
            return new(true, "Plano Ultimate Performance já está ativo; nenhuma alteração redundante foi aplicada.");

        if (!enabled)
        {
            if (!isUltimate)
                return new(true, "O plano atual não é Ultimate Performance; nenhuma alteração foi aplicada.");

            var restoreGuid = ReadPowerPlanBackup();
            if (!Guid.TryParse(restoreGuid, out var previousGuid)) restoreGuid = null;
            var restore = !string.IsNullOrWhiteSpace(restoreGuid)
                ? ProcessRunner.RunCommand("powercfg.exe", $"/setactive {previousGuid:D}", timeoutMs: 5000)
                : ProcessRunner.RunCommand("powercfg.exe", "/setactive SCHEME_BALANCED", timeoutMs: 5000);
            if (!restore.Success) return FromProcessResult(restore, "Plano de energia restaurado.");

            var restoredOutput = ProcessRunner.RunCommand("powercfg.exe", "/getactivescheme", timeoutMs: 3000);
            var restoredGuid = ExtractSchemeGuid(restoredOutput.Combined);
            var expectedGuid = !string.IsNullOrWhiteSpace(restoreGuid) ? previousGuid.ToString("D") : "381b4222-f694-41f0-9685-ff5bb260df2e";
            if (!restoredOutput.Success || restoredGuid?.Equals(expectedGuid, StringComparison.OrdinalIgnoreCase) != true)
                return new(false, "O comando de restauração terminou, mas o plano ativo não corresponde ao esperado; o backup foi preservado.");

            DeletePowerPlanBackup();
            return new(true, string.IsNullOrWhiteSpace(restoreGuid)
                ? "Ultimate Performance desativado; Plano Equilibrado ativado e verificado como fallback."
                : "Plano de energia anterior restaurado e verificado.");
        }

        if (!string.IsNullOrWhiteSpace(activeGuid) && !File.Exists(PowerPlanBackupPath))
            SavePowerPlanBackup(activeGuid);

        var schemes = ProcessRunner.RunCommand("powercfg.exe", "/list", timeoutMs: 3000).Combined;
        var existingGuid = Regex.Match(schemes, $@"(?:Power Scheme GUID|GUID do Esquema de Energia):\s*({ultimateGuid})\b", RegexOptions.IgnoreCase);
        if (!existingGuid.Success && !string.IsNullOrWhiteSpace(managedGuid))
            existingGuid = Regex.Match(schemes, $@"(?:Power Scheme GUID|GUID do Esquema de Energia):\s*({Regex.Escape(managedGuid)})\b", RegexOptions.IgnoreCase);
        if (existingGuid.Success)
        {
            var targetGuid = existingGuid.Groups[1].Value;
            var activate = ProcessRunner.RunCommand("powercfg.exe", $"/setactive {targetGuid}", timeoutMs: 5000);
            var existingActivation = FromProcessResult(activate, "Plano Ultimate Performance ativado.");
            if (!existingActivation.Success) return existingActivation;
            var activeAfter = ProcessRunner.RunCommand("powercfg.exe", "/getactivescheme", timeoutMs: 3000);
            return activeAfter.Success && ExtractSchemeGuid(activeAfter.Combined)?.Equals(targetGuid, StringComparison.OrdinalIgnoreCase) == true
                ? new(true, "Plano Ultimate Performance ativado e GUID verificado.")
                : new(false, "O comando terminou, mas o plano ativo não corresponde ao GUID solicitado.");
        }

        var duplicate = ProcessRunner.RunCommand("powercfg.exe", $"/duplicatescheme {ultimateGuid}", timeoutMs: 5000);
        var duplicated = FromProcessResult(duplicate, "Plano Ultimate Performance criado.");
        if (!duplicated.Success) return duplicated;

        var createdGuid = ExtractSchemeGuid(duplicate.Combined);
        if (string.IsNullOrWhiteSpace(createdGuid))
            return new(false, "O Windows criou um plano, mas não retornou um GUID verificável; o plano não será ativado automaticamente.");

        if (!SaveManagedUltimateGuid(createdGuid))
            return new(false, "O plano foi criado, mas não foi possível salvar sua identificação. O plano não será ativado para evitar confundir um plano personalizado.");

        var activateCreated = ProcessRunner.RunCommand("powercfg.exe", $"/setactive {createdGuid}", timeoutMs: 5000);
        var activation = FromProcessResult(activateCreated, "Plano Ultimate Performance ativado.");
        if (!activation.Success) return activation;

        var verification = ProcessRunner.RunCommand("powercfg.exe", "/getactivescheme", timeoutMs: 3000);
        var verifiedGuid = ExtractSchemeGuid(verification.Combined);
        return verification.Success && verifiedGuid?.Equals(createdGuid, StringComparison.OrdinalIgnoreCase) == true
            ? new(true, "Plano Ultimate Performance ativado e GUID verificado.")
            : new(false, "O comando terminou, mas o plano de energia ativo não corresponde ao GUID criado.");
    }

    private static string? ExtractSchemeGuid(string output) =>
        Regex.Match(output, @"(?:Power Scheme GUID|GUID do Esquema de Energia):\s*([0-9a-fA-F-]{36})", RegexOptions.IgnoreCase) is { Success: true } match
            ? match.Groups[1].Value
            : null;

    private static string? ReadManagedUltimateGuid()
    {
        try
        {
            return File.Exists(ManagedUltimatePlanPath) ? File.ReadAllText(ManagedUltimatePlanPath).Trim() : null;
        }
        catch (IOException exception)
        {
            System.Diagnostics.Trace.WriteLine($"[dlrow] GUID do plano Ultimate gerenciado não pôde ser lido: {exception.Message}");
            return null;
        }
    }

    private static bool SaveManagedUltimateGuid(string guid)
    {
        try
        {
            if (!Guid.TryParse(guid, out var parsed)) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(ManagedUltimatePlanPath)!);
            File.WriteAllText(ManagedUltimatePlanPath, parsed.ToString("D"));
            return true;
        }
        catch (IOException exception)
        {
            System.Diagnostics.Trace.WriteLine($"[dlrow] GUID do plano Ultimate gerenciado não pôde ser salvo: {exception.Message}");
            return false;
        }
    }

    private static string? ReadPowerPlanBackup()
    {
        try
        {
            return File.Exists(PowerPlanBackupPath) ? File.ReadAllText(PowerPlanBackupPath).Trim() : null;
        }
        catch (IOException exception)
        {
            System.Diagnostics.Trace.WriteLine($"[dlrow] backup do plano de energia indisponível: {exception.Message}");
            return null;
        }
    }

    private static void SavePowerPlanBackup(string guid)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PowerPlanBackupPath)!);
            File.WriteAllText(PowerPlanBackupPath, guid);
        }
        catch (IOException exception)
        {
            System.Diagnostics.Trace.WriteLine($"[dlrow] backup do plano de energia não salvo: {exception.Message}");
        }
    }

    private static void DeletePowerPlanBackup()
    {
        try
        {
            if (File.Exists(PowerPlanBackupPath)) File.Delete(PowerPlanBackupPath);
        }
        catch (IOException exception)
        {
            System.Diagnostics.Trace.WriteLine($"[dlrow] backup do plano de energia não removido: {exception.Message}");
        }
    }

    private static AdvancedHardwareActionResult SetDword(string path, string name, int value, string success)
    {
        // Corrige o custo de 300–800 ms e a dependência da política do PowerShell: a gravação é direta no registro.
        var result = RegistryService.SetDword(Registry.LocalMachine, path, name, value);
        return new(result.Success, result.Success ? success : result.Message);
    }

    private static AdvancedHardwareActionResult FromProcessResult(ProcessRunResult result, string success) =>
        result.Success
            ? new AdvancedHardwareActionResult(true, success)
            : new AdvancedHardwareActionResult(false, result.FriendlyMessage);
}
