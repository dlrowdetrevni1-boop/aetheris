using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace DlrowOptimizer;

public enum GameOptimizationProfile { Optimized, Extreme }
public sealed record GameOptimizationResult(bool Success, string Message, int FilesChanged);

public sealed class GameOptimizationService
{
    public Task<GameOptimizationResult> ApplyAsync(string gameId, IReadOnlyCollection<string> optionIds) => Task.Run(() => Apply(gameId, optionIds, GameFpsPreset.BalancedFps));
    public Task<GameOptimizationResult> ApplyAsync(string gameId, IReadOnlyCollection<string> optionIds, GameFpsPreset preset) => Task.Run(() => Apply(gameId, optionIds, preset));

    public Task<GameOptimizationResult> ApplyAsync(string gameId, GameOptimizationProfile profile)
    {
        var fileOptions = GameOptimizationCatalog.For(gameId)
            .Where(option => option.Kind == GameOptionKind.FileSetting)
            .Select(option => option.Id)
            .ToArray();
        return ApplyAsync(gameId, fileOptions);
    }

    private static GameOptimizationResult Apply(string gameId, IReadOnlyCollection<string> optionIds, GameFpsPreset preset)
    {
        try
        {
            if (optionIds.Count == 0) return NativeOnly(gameId);
            return gameId switch
            {
                "Valorant" => ApplyValorant(optionIds, preset),
                "Roblox" => ApplyRoblox(optionIds),
                "CS2" => ApplyCs2(optionIds, preset),
                "FiveM" => ApplyFiveM(optionIds),
                "Fortnite" => ApplyFortnite(optionIds, preset),
                "GTAV" => ApplyGtaV(optionIds, preset),
                "Apex" or "Warzone" or "LoL" => NativeOnly(gameId),
                _ => NativeOnly(gameId)
            };
        }
        catch (UnauthorizedAccessException) { return new(false, "Permissão negada ao gravar o arquivo de configuração. Feche o jogo e verifique as permissões da pasta.", 0); }
        catch (IOException exception) { return new(false, $"O arquivo de configuração está em uso ou indisponível: {exception.Message}", 0); }
        catch (Exception exception) { return new(false, exception.Message, 0); }
    }

    private static GameOptimizationResult ApplyValorant(IReadOnlyCollection<string> optionIds, GameFpsPreset preset)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VALORANT", "Saved", "Config");
        var file = FindFirst(root, "GameUserSettings.ini");
        if (file is null) return Missing("Valorant", "GamerUserSettings.ini/GameUserSettings.ini");
        if (!optionIds.Any(id => id is "valorant-vsync-off" or "valorant-resolution-quality" or "valorant-low-effects")) return NativeOnly("Valorant");
        Backup(file);
        var text = File.ReadAllText(file, Encoding.UTF8);
        if (optionIds.Contains("valorant-resolution-quality")) text = SetIniValue(text, "ScalabilityGroups", "sg.ResolutionQuality", preset switch { GameFpsPreset.Competitive => "80.000000", GameFpsPreset.Quality => "100.000000", _ => "90.000000" });
        if (optionIds.Contains("valorant-low-effects"))
        {
            var quality = preset switch { GameFpsPreset.Competitive => "0", GameFpsPreset.Quality => "2", _ => "1" };
            text = SetIniValue(text, "ScalabilityGroups", "sg.ShadowQuality", quality);
            text = SetIniValue(text, "ScalabilityGroups", "sg.EffectsQuality", quality);
        }
        if (optionIds.Contains("valorant-vsync-off")) text = SetIniValue(text, "/Script/Engine.GameUserSettings", "bUseVSync", "False");
        WriteTextAtomically(file, text);
        return Changed("Valorant", file);
    }

    private static GameOptimizationResult ApplyRoblox(IReadOnlyCollection<string> optionIds) => NativeOnly("Roblox");

    private static GameOptimizationResult ApplyCs2(IReadOnlyCollection<string> optionIds, GameFpsPreset preset)
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Counter-Strike 2", "cs2_machine_convars.vcfg"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Counter-Strike 2", "cs2_user_convars.vcfg"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Steam", "userdata")
        };
        var files = candidates.Take(2).Where(File.Exists).ToList();
        if (files.Count == 0 && Directory.Exists(candidates[2])) files = FindFiles(candidates[2], "cs2_*convars.vcfg").Take(2).ToList();
        if (files.Count == 0) return Missing("CS2", "cs2_machine_convars.vcfg/cs2_user_convars.vcfg");
        if (!optionIds.Any(id => id is "cs2-fps-unlimited" or "cs2-focus-sleep-off")) return NativeOnly("CS2");
        foreach (var file in files)
        {
            Backup(file);
            var text = File.ReadAllText(file, Encoding.UTF8);
            if (optionIds.Contains("cs2-fps-unlimited")) text = SetVcfgValue(text, "fps_max", preset == GameFpsPreset.Quality ? "300" : "0");
            if (optionIds.Contains("cs2-focus-sleep-off")) text = SetVcfgValue(text, "engine_no_focus_sleep", "0");
            WriteTextAtomically(file, text);
        }
        return Changed("CS2", string.Join(", ", files));
    }

    private static GameOptimizationResult ApplyFiveM(IReadOnlyCollection<string> optionIds)
    {
        return NativeOnly("FiveM");
        /*
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CitizenFX");
        var files = new[]
        {
            Path.Combine(appData, "FiveM", "FiveM Application Data", "citizenfx.ini"),
            Path.Combine(appData, "CitizenFX.ini"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiveM", "FiveM Application Data", "citizenfx.ini")
        }.Where(File.Exists).ToList();
        if (files.Count == 0) return Missing("FiveM", "citizenfx.ini");
        foreach (var file in files)
        {
            Backup(file);
            var text = File.ReadAllText(file, Encoding.UTF8);
            text = SetIniValue(text, "Game", "UpdateChannel", "production");
            if (profile == GameOptimizationProfile.Extreme) text = SetIniValue(text, "Game", "DisableNUI", "true");
            WriteTextAtomically(file, text);
        }
        return Changed("FiveM", string.Join(", ", files));
        */
    }

    private static GameOptimizationResult ApplyFortnite(IReadOnlyCollection<string> optionIds, GameFpsPreset preset)
    {
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortniteGame", "Saved", "Config", "WindowsClient", "GameUserSettings.ini");
        if (!File.Exists(file)) return Missing("Fortnite", "GameUserSettings.ini");
        if (!optionIds.Any(id => id is "fortnite-vsync-off" or "fortnite-shadows-effects" or "fortnite-frame-limit")) return NativeOnly("Fortnite");
        Backup(file);
        var text = File.ReadAllText(file, Encoding.UTF8);
        if (optionIds.Contains("fortnite-vsync-off")) text = SetIniValue(text, "/Script/FortniteGame.FortGameUserSettings", "bUseVSync", "False");
        if (optionIds.Contains("fortnite-shadows-effects"))
        {
            var quality = preset switch { GameFpsPreset.Competitive => "0", GameFpsPreset.Quality => "2", _ => "1" };
            text = SetIniValue(text, "ScalabilityGroups", "sg.ShadowQuality", quality);
            text = SetIniValue(text, "ScalabilityGroups", "sg.EffectsQuality", quality);
        }
        if (optionIds.Contains("fortnite-frame-limit")) text = SetIniValue(text, "/Script/Engine.GameUserSettings", "FrameRateLimit", "0.000000");
        WriteTextAtomically(file, text);
        return Changed("Fortnite", file);
    }

    private static GameOptimizationResult ApplyGtaV(IReadOnlyCollection<string> optionIds, GameFpsPreset preset)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Rockstar Games", "GTAV");
        var file = FindFirst(root, "commandline.txt");
        if (file is null) return Missing("GTA V", "commandline.txt");
        if (!optionIds.Any(id => id is "gtav-frame-limit" or "gtav-grass-shadow" or "gtav-postfx-reflection")) return NativeOnly("GTA V");
        Backup(file);
        var text = File.ReadAllText(file, Encoding.UTF8);
        if (optionIds.Contains("gtav-frame-limit")) text = SetCommandLineArg(text, "-frameLimit", "0");
        if (optionIds.Contains("gtav-grass-shadow"))
        {
            var quality = preset switch { GameFpsPreset.Competitive => "0", GameFpsPreset.Quality => "2", _ => "1" };
            text = SetCommandLineArg(text, "-grassQuality", quality);
            text = SetCommandLineArg(text, "-shadowQuality", quality);
        }
        if (optionIds.Contains("gtav-postfx-reflection"))
        {
            var quality = preset switch { GameFpsPreset.Competitive => "0", GameFpsPreset.Quality => "2", _ => "1" };
            text = SetCommandLineArg(text, "-postFX", quality);
            text = SetCommandLineArg(text, "-reflectionQuality", quality);
        }
        WriteTextAtomically(file, text);
        return Changed("GTA V", file);
    }

    public Task<GameOptimizationResult> RestoreAsync(string gameId) => Task.Run(() => Restore(gameId));

    private static GameOptimizationResult Restore(string gameId)
    {
        try
        {
            var restored = 0;
            var failures = new List<string>();
            var fileBackupService = new FileBackupService();
            foreach (var file in RestoreTargets(gameId))
            {
                var result = fileBackupService.RestoreLatest(file);
                if (result.Success)
                {
                    restored++;
                }
                else if (!result.Message.StartsWith("Nenhum backup anterior", StringComparison.OrdinalIgnoreCase))
                {
                    failures.Add(result.Message);
                }
            }

            if (failures.Count > 0)
                return new(false, $"Restauração parcial de {gameId}: {restored} arquivo(s) restaurado(s); {string.Join(" | ", failures)}", restored);
            return restored == 0
                ? new(false, $"Nenhum backup do perfil de {gameId} foi encontrado; o arquivo original não foi alterado.", 0)
                : new(true, $"Backup íntegro restaurado para {gameId}. {restored} arquivo(s) revertido(s).", restored);
        }
        catch (UnauthorizedAccessException) { return new(false, "Permissão negada ao restaurar o backup. Feche o jogo e verifique as permissões da pasta.", 0); }
        catch (IOException exception) { return new(false, $"Não foi possível restaurar o backup porque o arquivo está em uso: {exception.Message}", 0); }
        catch (Exception exception) { return new(false, exception.Message, 0); }
    }

    private static IEnumerable<string> RestoreTargets(string gameId) => gameId switch
    {
        "Valorant" => ExistingFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VALORANT", "Saved", "Config"), "GameUserSettings.ini"),
        "Roblox" => ExistingRobloxSettings(),
        "CS2" => ExistingCs2Settings(),
        "FiveM" => ExistingFiles(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "citizenfx.ini", "CitizenFX"),
        "Fortnite" => ExistingFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortniteGame", "Saved", "Config", "WindowsClient"), "GameUserSettings.ini"),
        "GTAV" => ExistingFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Rockstar Games", "GTAV"), "commandline.txt"),
        _ => Enumerable.Empty<string>()
    };

    private static IEnumerable<string> ExistingFiles(string root, string fileName, string? nestedRoot = null)
    {
        var searchRoot = string.IsNullOrWhiteSpace(nestedRoot) ? root : Path.Combine(root, nestedRoot);
        if (!Directory.Exists(searchRoot)) return Enumerable.Empty<string>();

        var originals = Directory.EnumerateFiles(searchRoot, fileName, SearchOption.AllDirectories);
        var backupTargets = Directory.EnumerateFiles(searchRoot, fileName + ".dlrow-backup-*", SearchOption.AllDirectories)
            .Where(path => !path.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
            .Select(path =>
            {
                var marker = path.LastIndexOf(".dlrow-backup-", StringComparison.OrdinalIgnoreCase);
                return marker > 0 ? path[..marker] : null;
            })
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!);

        return originals.Concat(backupTargets).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IEnumerable<string> ExistingRobloxSettings()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "Versions");
        return ExistingFiles(root, "ClientAppSettings.json");
    }

    private static IEnumerable<string> ExistingCs2Settings()
    {
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Counter-Strike 2");
        var userdata = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Steam", "userdata");
        return ExistingFiles(local, "cs2_*convars.vcfg").Concat(ExistingFiles(userdata, "cs2_*convars.vcfg"));
    }

    private static GameOptimizationResult Missing(string game, string expected) => new(false, $"Configuração do {game} não encontrada ({expected}); nenhuma alteração foi feita.", 0);

    private static GameOptimizationResult Changed(string game, string file) => new(true, $"Opções específicas aplicadas em {game}. Backup criado antes da gravação: {file}.", 1);

    private static GameOptimizationResult NativeOnly(string game) => new(true, $"{game}: opções nativas/diagnósticas selecionadas; nenhuma gravação de arquivo foi feita.", 0);

    private static string? FindFirst(string root, string fileName) => Directory.Exists(root) ? Directory.EnumerateFiles(root, fileName, SearchOption.AllDirectories).FirstOrDefault() : null;
    private static IEnumerable<string> FindFiles(string root, string pattern) => Directory.Exists(root) ? Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories) : Enumerable.Empty<string>();

    private static void Backup(string file)
    {
        _ = new FileBackupService().CreateBackup(file);
    }

    private static void WriteTextAtomically(string file, string content)
    {
        var temporaryFile = file + ".dlrow-temp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporaryFile, content, new UTF8Encoding(false));
            File.Move(temporaryFile, file, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryFile)) File.Delete(temporaryFile);
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"[dlrow] GameOptimizationService: temporário não removido {temporaryFile}: {exception.Message}");
            }
        }
    }

    private static string SetIniValue(string text, string section, string key, string value)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var sectionIndex = lines.FindIndex(line => line.Trim().Equals("[" + section + "]", StringComparison.OrdinalIgnoreCase));
        if (sectionIndex < 0) { lines.Add("[" + section + "]"); lines.Add(key + "=" + value); return string.Join(Environment.NewLine, lines); }
        var nextSection = lines.FindIndex(sectionIndex + 1, line => line.TrimStart().StartsWith("[", StringComparison.Ordinal));
        if (nextSection < 0) nextSection = lines.Count;
        var keyIndex = Enumerable.Range(sectionIndex + 1, nextSection - sectionIndex - 1).FirstOrDefault(i => lines[i].TrimStart().StartsWith(key + "=", StringComparison.OrdinalIgnoreCase));
        if (keyIndex > 0) lines[keyIndex] = key + "=" + value; else lines.Insert(nextSection, key + "=" + value);
        return string.Join(Environment.NewLine, lines);
    }

    private static string SetVcfgValue(string text, string key, string value)
    {
        var pattern = $"\"{key}\"\\s*\"[^\"]*\"";
        var replacement = $"\"{key}\"\t\t\"{value}\"";
        return System.Text.RegularExpressions.Regex.Replace(text, pattern, replacement, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private static string SetCommandLineArg(string text, string argument, string value)
    {
        var tokens = text.Replace("\r\n", "\n").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        var index = tokens.FindIndex(token => token.Equals(argument, StringComparison.OrdinalIgnoreCase));
        if (index < 0) { tokens.Add(argument); tokens.Add(value); }
        else if (index + 1 < tokens.Count && !tokens[index + 1].StartsWith("-", StringComparison.Ordinal)) tokens[index + 1] = value;
        else tokens.Insert(index + 1, value);
        return string.Join(Environment.NewLine, tokens);
    }

    private static string SetXmlValue(string text, string key, string value)
    {
        var pattern = $"(<{key}\\s+value=\\\")[^\\\"]*(\\\"\\s*/>)";
        return System.Text.RegularExpressions.Regex.Replace(text, pattern, $"$1{value}$2", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }
}
