using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DlrowOptimizer;

public enum GpuManufacturer
{
    Nvidia,
    Amd,
    Intel
}

public sealed record GpuOptimizationPlan(
    bool Hags,
    bool GameMode,
    bool DisableGameDvr,
    bool FullscreenOptimizations,
    bool HighPerformancePowerPlan)
{
    public bool HasAny => Hags || GameMode || DisableGameDvr || FullscreenOptimizations || HighPerformancePowerPlan;
}

public sealed record GpuOptimizationState(
    bool HagsAvailable,
    bool HagsEnabled,
    bool GameModeEnabled,
    bool GameDvrEnabled,
    bool FullscreenOptimizationsEnabled,
    string? ActivePowerScheme,
    string PowerSchemeDescription);

public sealed record GpuOptimizationResult(bool Success, bool Changed, string Message, string Detail = "");

/// <summary>
/// Aplica somente ajustes do Windows que podem ser lidos de volta e restaurados.
/// Não altera overclock, tensão, BIOS, memória de vídeo ou perfis privados do driver.
/// </summary>
public sealed class GpuOptimizationService
{
    private const string GraphicsDriversPath = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
    private const string GameBarPath = @"Software\Microsoft\GameBar";
    private const string GameConfigStorePath = @"System\GameConfigStore";
    private const string GameDvrPath = @"Software\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string BackupFileName = "gpu-optimization-backup.json";

    private static string BackupPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlrowOptimizer",
        BackupFileName);

    private sealed record Backup(
        int? Hags,
        int? GameMode,
        int? GameDvr,
        int? AppCapture,
        int? Fso,
        int? DisableDxMaxAptitudes,
        string? PowerSchemeGuid,
        string Manufacturer);

    public bool HasBackup => File.Exists(BackupPath);

    public Task<GpuOptimizationState> ReadStateAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => ReadState(cancellationToken), cancellationToken);

    public Task<GpuOptimizationResult> OptimizeAsync(
        GpuManufacturer manufacturer,
        HardwareProfile profile,
        GpuOptimizationPlan plan,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Optimize(manufacturer, profile, plan, cancellationToken), cancellationToken);

    public Task<GpuOptimizationResult> RestoreAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Restore(cancellationToken), cancellationToken);

    public static GpuManufacturer? DetectManufacturer(HardwareProfile profile)
    {
        if (profile.IsNvidiaGpu) return GpuManufacturer.Nvidia;
        if (profile.IsAmdGpu) return GpuManufacturer.Amd;
        if (profile.IsIntelGpu) return GpuManufacturer.Intel;
        return null;
    }

    public static string ManufacturerLabel(GpuManufacturer manufacturer) => manufacturer switch
    {
        GpuManufacturer.Nvidia => "NVIDIA",
        GpuManufacturer.Amd => "AMD",
        GpuManufacturer.Intel => "Intel",
        _ => manufacturer.ToString()
    };

    private static GpuOptimizationState ReadState(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var hagsAvailable = RegistryService.KeyExists(Registry.LocalMachine, GraphicsDriversPath);
        var hagsEnabled = hagsAvailable && RegistryService.ReadDword(Registry.LocalMachine, GraphicsDriversPath, "HwSchMode") == 2;
        var gameMode = RegistryService.ReadDword(Registry.CurrentUser, GameBarPath, "AutoGameModeEnabled") == 1;
        var gameDvr = RegistryService.ReadDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_Enabled") == 1
                      || RegistryService.ReadDword(Registry.CurrentUser, GameDvrPath, "AppCaptureEnabled") == 1;
        var fso = RegistryService.ReadDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_FSEBehaviorMode") == 2
                  && RegistryService.ReadDword(Registry.CurrentUser, GameConfigStorePath, "DisabledDXMAXAptitudes") == 1;
        var power = ReadActivePowerSchemeData();

        return new GpuOptimizationState(hagsAvailable, hagsEnabled, gameMode, gameDvr, fso, power.Guid, power.Description);
    }

    private static GpuOptimizationResult Optimize(
        GpuManufacturer manufacturer,
        HardwareProfile profile,
        GpuOptimizationPlan plan,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var detected = DetectManufacturer(profile);
        if (detected is null)
            return new(false, false, "GPU não confirmada", "O Windows não informou um fabricante compatível. Nenhuma alteração foi feita.");

        if (detected != manufacturer)
        {
            return new(
                false,
                false,
                "Fabricante incorreto",
                $"A GPU detectada é {ManufacturerLabel(detected.Value)} ({profile.GpuName}), não {ManufacturerLabel(manufacturer)}. Nenhuma alteração foi feita.");
        }

        if (!plan.HasAny)
            return new(false, false, "Nenhuma otimização selecionada", "Marque pelo menos um ajuste antes de continuar.");

        var backup = ReadBackup();
        if (backup is not null && !string.Equals(backup.Manufacturer, ManufacturerLabel(manufacturer), StringComparison.OrdinalIgnoreCase))
        {
            return new(false, false, "Backup incompatível", $"O backup salvo pertence à fabricante {backup.Manufacturer}. Reverta-o antes de otimizar novamente.");
        }

        if (backup is null)
        {
            backup = new Backup(
                RegistryService.ReadDword(Registry.LocalMachine, GraphicsDriversPath, "HwSchMode"),
                RegistryService.ReadDword(Registry.CurrentUser, GameBarPath, "AutoGameModeEnabled"),
                RegistryService.ReadDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_Enabled"),
                RegistryService.ReadDword(Registry.CurrentUser, GameDvrPath, "AppCaptureEnabled"),
                RegistryService.ReadDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_FSEBehaviorMode"),
                RegistryService.ReadDword(Registry.CurrentUser, GameConfigStorePath, "DisabledDXMAXAptitudes"),
                ReadActivePowerSchemeData().Guid,
                ManufacturerLabel(manufacturer));
            if (!SaveBackup(backup))
            {
                return new(false, false, "Backup não criado", "A otimização foi interrompida para não alterar o Windows sem uma cópia restaurável.");
            }
        }

        var details = new List<string>();
        var succeeded = 0;
        var changed = false;
        var state = ReadState(cancellationToken);

        if (plan.Hags)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!state.HagsAvailable)
            {
                details.Add("HAGS não está disponível neste Windows/driver.");
            }
            else if (state.HagsEnabled)
            {
                details.Add("HAGS já estava ativado.");
                succeeded++;
            }
            else
            {
                var result = RegistryService.SetDword(Registry.LocalMachine, GraphicsDriversPath, "HwSchMode", 2);
                if (result.Success)
                {
                    details.Add("HAGS ativado; o Windows pode exigir reinicialização.");
                    succeeded++;
                    changed = true;
                }
                else details.Add($"HAGS não alterado: {result.Message}");
            }
        }

        if (plan.GameMode)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (state.GameModeEnabled)
            {
                details.Add("Game Mode já estava ativado.");
                succeeded++;
            }
            else
            {
                var result = RegistryService.SetDword(Registry.CurrentUser, GameBarPath, "AutoGameModeEnabled", 1);
                if (result.Success)
                {
                    details.Add("Game Mode ativado para priorizar a sessão de jogos.");
                    succeeded++;
                    changed = true;
                }
                else details.Add($"Game Mode não alterado: {result.Message}");
            }
        }

        if (plan.DisableGameDvr)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!state.GameDvrEnabled)
            {
                details.Add("Capturas/Game DVR já estavam desativadas.");
                succeeded++;
            }
            else
            {
                var first = RegistryService.SetDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_Enabled", 0);
                var second = first.Success
                    ? RegistryService.SetDword(Registry.CurrentUser, GameDvrPath, "AppCaptureEnabled", 0)
                    : first;
                if (first.Success && second.Success)
                {
                    details.Add("Capturas em segundo plano e Game DVR desativados para o usuário atual.");
                    succeeded++;
                    changed = true;
                }
                else
                {
                    RegistryService.RestoreDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_Enabled", backup.GameDvr);
                    details.Add($"Game DVR não alterado: {second.Message}");
                }
            }
        }

        if (plan.FullscreenOptimizations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (state.FullscreenOptimizationsEnabled)
            {
                details.Add("Otimizações de tela cheia já estavam configuradas.");
                succeeded++;
            }
            else
            {
                var first = RegistryService.SetDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_FSEBehaviorMode", 2);
                var second = first.Success
                    ? RegistryService.SetDword(Registry.CurrentUser, GameConfigStorePath, "DisabledDXMAXAptitudes", 1)
                    : first;
                if (first.Success && second.Success)
                {
                    details.Add("Otimizações de tela cheia configuradas para jogos compatíveis.");
                    succeeded++;
                    changed = true;
                }
                else
                {
                    RegistryService.RestoreDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_FSEBehaviorMode", backup.Fso);
                    details.Add($"Tela cheia não alterada: {second.Message}");
                }
            }
        }

        if (plan.HighPerformancePowerPlan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var before = ReadActivePowerSchemeData().Guid;
            var power = ProcessRunner.RunCommand("powercfg.exe", "/setactive SCHEME_MIN", timeoutMs: 10000);
            if (power.Started && power.ExitCode == 0)
            {
                var after = ReadActivePowerSchemeData().Guid;
                details.Add("Plano de energia de alto desempenho ativado.");
                succeeded++;
                changed |= !string.Equals(before, after, StringComparison.OrdinalIgnoreCase);
            }
            else details.Add($"Plano de energia não alterado: {Describe(power)}");
        }

        var vendorNote = manufacturer switch
        {
            GpuManufacturer.Amd => "Nenhum overclock ou undervolt foi aplicado; o AMD Software continua responsável pelo tuning da Radeon.",
            GpuManufacturer.Nvidia => "Nenhum perfil privado do driver foi forçado; o ajuste usa controles documentados do Windows.",
            GpuManufacturer.Intel => "Nenhum parâmetro privado do driver foi forçado; o ajuste usa controles documentados do Windows.",
            _ => string.Empty
        };
        details.Add(vendorNote);

        var success = succeeded > 0;
        return new(
            success,
            changed,
            success ? $"Otimização {ManufacturerLabel(manufacturer)} concluída" : "Otimização não concluída",
            string.Join(" ", details));
    }

    private static GpuOptimizationResult Restore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var backup = ReadBackup();
        if (backup is null)
            return new(false, false, "Nenhum backup de GPU", "Ainda não existe uma otimização de GPU restaurável nesta conta.");

        var details = new List<string>();
        var success = true;
        var changed = false;

        if (RegistryService.KeyExists(Registry.LocalMachine, GraphicsDriversPath))
        {
            var before = RegistryService.ReadDword(Registry.LocalMachine, GraphicsDriversPath, "HwSchMode");
            var result = RegistryService.RestoreDword(Registry.LocalMachine, GraphicsDriversPath, "HwSchMode", backup.Hags);
            success &= result.Success;
            changed |= before != backup.Hags;
            details.Add(result.Success ? "HAGS restaurado." : $"HAGS não restaurado: {result.Message}");
        }
        else details.Add("HAGS não está disponível neste Windows/driver.");

        cancellationToken.ThrowIfCancellationRequested();
        var gameModeBefore = RegistryService.ReadDword(Registry.CurrentUser, GameBarPath, "AutoGameModeEnabled");
        var gameMode = RegistryService.RestoreDword(Registry.CurrentUser, GameBarPath, "AutoGameModeEnabled", backup.GameMode);
        success &= gameMode.Success;
        changed |= gameModeBefore != backup.GameMode;
        details.Add(gameMode.Success ? "Game Mode restaurado." : $"Game Mode não restaurado: {gameMode.Message}");

        cancellationToken.ThrowIfCancellationRequested();
        var gameDvrBefore = RegistryService.ReadDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_Enabled");
        var gameDvr = RegistryService.RestoreDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_Enabled", backup.GameDvr);
        var capture = gameDvr.Success
            ? RegistryService.RestoreDword(Registry.CurrentUser, GameDvrPath, "AppCaptureEnabled", backup.AppCapture)
            : gameDvr;
        success &= gameDvr.Success && capture.Success;
        changed |= gameDvrBefore != backup.GameDvr;
        details.Add(gameDvr.Success && capture.Success ? "Game DVR e capturas restaurados." : $"Game DVR não restaurado: {capture.Message}");

        cancellationToken.ThrowIfCancellationRequested();
        var fsoBefore = RegistryService.ReadDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_FSEBehaviorMode");
        var fso = RegistryService.RestoreDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_FSEBehaviorMode", backup.Fso);
        var dx = fso.Success
            ? RegistryService.RestoreDword(Registry.CurrentUser, GameConfigStorePath, "DisabledDXMAXAptitudes", backup.DisableDxMaxAptitudes)
            : fso;
        success &= fso.Success && dx.Success;
        changed |= fsoBefore != backup.Fso;
        details.Add(fso.Success && dx.Success ? "Configuração de tela cheia restaurada." : $"Tela cheia não restaurada: {dx.Message}");

        cancellationToken.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(backup.PowerSchemeGuid))
        {
            var before = ReadActivePowerSchemeData().Guid;
            var power = ProcessRunner.RunCommand("powercfg.exe", $"/setactive {backup.PowerSchemeGuid}", timeoutMs: 10000);
            var after = ReadActivePowerSchemeData().Guid;
            success &= power.Started && power.ExitCode == 0;
            changed |= !string.Equals(before, after, StringComparison.OrdinalIgnoreCase);
            details.Add(power.Started && power.ExitCode == 0
                ? "Plano de energia anterior restaurado."
                : $"Plano de energia não restaurado: {Describe(power)}");
        }

        return new(
            success,
            changed,
            success ? "Otimização de GPU revertida" : "Restauração incompleta",
            string.Join(" ", details));
    }

    private static Backup? ReadBackup()
    {
        try
        {
            if (!File.Exists(BackupPath)) return null;
            return JsonSerializer.Deserialize<Backup>(File.ReadAllText(BackupPath));
        }
        catch { return null; }
    }

    private static bool SaveBackup(Backup backup)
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

    private static (string? Guid, string Description) ReadActivePowerSchemeData()
    {
        var result = ProcessRunner.RunCommand("powercfg.exe", "/getactivescheme", timeoutMs: 5000);
        if (!result.Started) return (null, "indisponível");
        var match = Regex.Match(result.Combined, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");
        if (!match.Success) return (null, "indisponível");
        var description = result.Combined[(match.Index + match.Length)..].Trim().TrimStart('(', ' ', ':').TrimEnd(')', '\r', '\n', ' ');
        return (match.Value, string.IsNullOrWhiteSpace(description) ? "plano ativo" : description);
    }

    private static string Describe(ProcessRunResult result)
    {
        var detail = new[] { result.Failure, result.Error, result.Output }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .FirstOrDefault();
        return string.IsNullOrWhiteSpace(detail) ? result.FriendlyMessage : detail;
    }
}
