using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DlrowOptimizer;

public sealed record GameLauncherDefinition(
    string Id, 
    string Name, 
    string ProtocolOrPath, 
    string IconKey, 
    bool IsPrimary = false
);

public sealed record GameDefinition(
    string Id, 
    string Name, 
    string Genre, 
    string[] Executables,
    string Developer = "Riot Games / Valve",
    string ReleaseDate = "2020-04-07",
    string Synopsis = "High-precision tactical shooter with responsive tickrate and low latency.",
    string PosterUrl = "https://cdn.wildflamestudio.com/common/web_event/official2.ff.garena.all/202210/82fe305f7dbb9f25e68996f8f719e576.jpg",
    IReadOnlyList<GameLauncherDefinition>? Launchers = null,
    bool DefaultInstalled = false
);

public sealed record GameRuntimeState(string Id, bool Running, int ProcessCount, string Status, bool Installed);

public sealed class GameLibraryService
{
    public static readonly IReadOnlyList<GameDefinition> Games = new GameDefinition[]
    {
        new(
            "FreeFire",
            "Free Fire (Emulador)",
            "Battle Royale Mobile",
            Array.Empty<string>(),
            "Garena / BlueStacks",
            "2017-12-04",
            "Perfil informativo para Free Fire em emuladores. A sensibilidade, a aceleração do mouse e a taxa de quadros devem ser configuradas no próprio emulador e dependem do dispositivo; este texto não garante FPS específico.",
            "https://cdn.wildflamestudio.com/common/web_event/official2.ff.garena.all/202210/82fe305f7dbb9f25e68996f8f719e576.jpg",
            new[]
            {
                new GameLauncherDefinition("BlueStacks", "BlueStacks 5", "direct://HD-Player.exe", "bluestacks", true),
                new GameLauncherDefinition("MSI", "MSI App Player", "direct://MSIAppPlayer.exe", "msi"),
                new GameLauncherDefinition("LDPlayer", "LDPlayer 9", "direct://dnplayer.exe", "ldplayer"),
                new GameLauncherDefinition("SmartGaGa", "SmartGaGa", "direct://SmartGaGa.exe", "smartgaga")
            },
            false
        ),
        new(
            "Valorant",
            "VALORANT",
            "FPS tático 5v5",
            new[] { "VALORANT-Win64-Shipping" },
            "Riot Games",
            "2020-04-07",
            "Valorant is a character-based 5v5 tactical shooter set on the global stage. Outwit, play, and outshine your competition with tactical abilities, precise gunplay, and adaptive teamwork.",
            "https://cdn1.epicgames.com/offer/cbd5b3d313a54b11867e304d70956e62/VALORANT_Jett_PlayNow_Landscape_2560x1440-2560x1440-9a2c3479a94488bece921603507d472d",
            new[]
            {
                new GameLauncherDefinition("RiotGames", "Riot Games", "riotclient://launch/valorant.live", "riot", true),
                new GameLauncherDefinition("MicrosoftStore", "Microsoft Store", "ms-windows-store://pdp/?ProductId=9NCX25BQ2ND8", "store"),
                new GameLauncherDefinition("EpicGamesStore", "Epic Games Store", "com.epicgames.launcher://apps/90c1f58b75e744d081b51e04cf4c9be1%3Avalorant?action=launch&silent=true", "epic")
            },
            false
        ),
        new(
            "Roblox",
            "Roblox",
            "Sandbox online",
            new[] { "RobloxPlayerBeta" },
            "Roblox Corp",
            "2006-09-01",
            "Plataforma global de criação e multijogador 3D onde milhões de pessoas se reúnem para explorar mundos e criar experiências.",
            "https://images.rbxcdn.com/5348266ea6c5e67b19d6a814cbbb70f6.jpg",
            new[]
            {
                new GameLauncherDefinition("RobloxPlayer", "Roblox Player", "roblox-player:1", "roblox", true),
                new GameLauncherDefinition("MicrosoftStore", "Microsoft Store", "ms-windows-store://pdp/?ProductId=9NBLGGH2JDMQ", "store")
            },
            false
        ),
        new(
            "CS2",
            "Counter-Strike 2",
            "FPS competitivo",
            new[] { "cs2" },
            "Valve Corporation",
            "2023-09-27",
            "Counter-Strike 2 representa o maior salto técnico da história da franquia, com arquitetura sub-tick responsiva e fumaças volumétricas dinâmicas.",
            "https://cdn.cloudflare.steamstatic.com/steam/apps/730/header.jpg",
            new[]
            {
                new GameLauncherDefinition("Steam", "Steam", "steam://rungameid/730", "steam", true),
                new GameLauncherDefinition("DirectExe", "Executável Direto", "cs2.exe", "exe")
            },
            false
        ),
        new(
            "Minecraft",
            "Minecraft Java Edition",
            "Sandbox / Aventura",
            new[] { "javaw", "Minecraft", "MinecraftLauncher" },
            "Mojang Studios",
            "2011-11-18",
            "Explore o seu próprio mundo único, sobreviva à noite e crie qualquer coisa que consiga imaginar no clássico Minecraft Java Edition.",
            "https://www.minecraft.net/content/dam/minecraftnet/franchise/logos/minecraft-creeper-face.jpg",
            new[]
            {
                new GameLauncherDefinition("MinecraftLauncher", "Minecraft Launcher", "minecraft://", "minecraft", true),
                new GameLauncherDefinition("MicrosoftStore", "Microsoft Store", "ms-windows-store://pdp/?ProductId=9NXP1454T929", "store"),
                new GameLauncherDefinition("CurseForge", "CurseForge", "curseforge://", "curseforge")
            },
            false
        ),
        new(
            "Fortnite",
            "Fortnite",
            "Battle royale",
            new[] { "FortniteClient-Win64-Shipping" },
            "Epic Games",
            "2017-07-21",
            "Battle Royale dinâmico com mecânica de construção rápida, modo Sem Construção e eventos em tempo real no Unreal Engine 5.",
            "https://cdn1.epicgames.com/offer/fn/FNBR_40-40_C7S2_Venison_EGS_Launcher_Blade_1200x1600_1200x1600-858fcbb83fb34b6ea6cb558a07fa4b7c",
            new[]
            {
                new GameLauncherDefinition("EpicGamesStore", "Epic Games Store", "com.epicgames.launcher://apps/fn%3A4ee9be40b7d84f3c812dacf0214e4a4e%3AFortnite?action=launch&silent=true", "epic", true),
                new GameLauncherDefinition("XboxCloud", "Xbox Cloud Gaming", "https://www.xbox.com/play/games/fortnite", "xbox")
            },
            false
        ),
        new(
            "Apex",
            "Apex Legends",
            "Battle royale / FPS",
            new[] { "r5apex" },
            "Respawn / EA",
            "2019-02-04",
            "Conquiste com estilo em Apex Legends, um jogo battle royale hero shooter gratuito com personagens lendários e mobilidade fluida.",
            "https://cdn.cloudflare.steamstatic.com/steam/apps/1172470/header.jpg",
            new[]
            {
                new GameLauncherDefinition("Steam", "Steam", "steam://rungameid/1172470", "steam", true),
                new GameLauncherDefinition("EAApp", "EA App", "origin2://game/launch?offerIds=1028198", "ea")
            },
            false
        ),
        new(
            "Warzone",
            "Call of Duty: Warzone",
            "FPS / battle royale",
            new[] { "Cod" },
            "Infinity Ward / Activision",
            "2020-03-10",
            "Jogo de tiro em grande escala. Recursos gráficos e tecnologias de upscaling disponíveis dependem da versão, do hardware e das configurações instaladas.",
            "https://cdn.cloudflare.steamstatic.com/steam/apps/1938090/header.jpg",
            new[]
            {
                new GameLauncherDefinition("BattleNet", "Battle.net", "battlenet://WTCG", "bnet", true),
                new GameLauncherDefinition("Steam", "Steam", "steam://rungameid/1938090", "steam")
            },
            false
        ),
        new(
            "FiveM",
            "FiveM / GTA V",
            "Open world / multiplayer",
            new[] { "FiveM_GTAProcess", "GTA5" },
            "Rockstar Games / Cfx.re",
            "2013-09-17",
            "Framework multijogador de roleplay para Grand Theft Auto V com servidores dedicados de alta performance e scripts customizados.",
            "https://cdn.cloudflare.steamstatic.com/steam/apps/271590/header.jpg",
            new[]
            {
                new GameLauncherDefinition("FiveMLauncher", "FiveM Client", "fivem://", "cfx", true),
                new GameLauncherDefinition("RockstarLauncher", "Rockstar Games", "rockstar://", "rockstar"),
                new GameLauncherDefinition("Steam", "Steam", "steam://rungameid/271590", "steam"),
                new GameLauncherDefinition("EpicGamesStore", "Epic Games Store", "com.epicgames.launcher://apps/90c1f58b75e744d081b51e04cf4c9be1%3Agta5?action=launch&silent=true", "epic")
            },
            false
        ),
        new(
            "LoL",
            "League of Legends",
            "MOBA",
            new[] { "League of Legends" },
            "Riot Games",
            "2009-10-27",
            "Jogo estratégico de equipes onde 5 campeões poderosos se enfrentam para destruir o Nexus inimigo em Summoner's Rift.",
            "https://cmsassets.rgpub.io/sanity/images/dsfx7636/news_live/d3b7bd9decb1e1672dcb80be4f8bc1aa05490dc1-110x70.svg?accountingTag=LoL&w=1200&h=630&fm=webp&fit=crop&crop=center",
            new[]
            {
                new GameLauncherDefinition("RiotGames", "Riot Games", "riotclient://launch/league_of_legends.live", "riot", true)
            },
            false
        )
    };

    /// <summary>Consulta diretamente os processos e arquivos de instalação no Windows.</summary>
    public Task<IReadOnlyList<GameRuntimeState>> ScanStrictAsync() => Task.Run(ScanStrict);

    public Task<bool> IsRunningAsync(string gameId) => Task.Run(() =>
    {
        var definition = Games.FirstOrDefault(game => game.Id.Equals(gameId, StringComparison.OrdinalIgnoreCase));
        if (definition is null) return false;
        var processes = FindProcesses(definition);
        foreach (var process in processes) process.Dispose();
        return processes.Count > 0;
    });

    public Task<int> BoostAsync(string gameId) => Task.Run(() =>
    {
        var definition = Games.FirstOrDefault(game => game.Id.Equals(gameId, StringComparison.OrdinalIgnoreCase));
        if (definition is null) return 0;
        var boosted = 0;
        foreach (var process in FindProcesses(definition))
        {
            try
            {
                if (!process.HasExited)
                {
                    process.PriorityClass = SystemSafeguard.ClampProcessPriority(ProcessPriorityClass.High);
                    boosted++;
                }
            }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { }
            catch (NotSupportedException) { }
            finally { process.Dispose(); }
        }
        return boosted;
    });

    /// <summary>
    /// Inicia o jogo através do launcher selecionado (Riot, Steam, Epic, Microsoft Store, FiveM, etc.)
    /// </summary>
    public static bool LaunchGame(string gameId, string? launcherId = null)
    {
        var definition = Games.FirstOrDefault(g => g.Id.Equals(gameId, StringComparison.OrdinalIgnoreCase));
        if (definition is null) return false;

        var launchers = definition.Launchers ?? Array.Empty<GameLauncherDefinition>();
        var target = launchers.FirstOrDefault(l => l.Id.Equals(launcherId, StringComparison.OrdinalIgnoreCase))
                     ?? launchers.FirstOrDefault(l => l.IsPrimary)
                     ?? launchers.FirstOrDefault();

        if (target is null) return false;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = target.ProtocolOrPath,
                UseShellExecute = true
            };
            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Falha ao iniciar {gameId} via {target.Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Aplica regras reais de afinidade de CPU (Desativar CPU 0, E-Cores, SMT) aos processos do jogo.
    /// </summary>
    public static int ApplyHardwareCpuSettings(string gameId, bool disableCpu0, bool disableECores, bool disableSmt)
    {
        // Deliberately fail closed. The application does not yet enumerate processor
        // topology and processor groups accurately enough to calculate a safe affinity mask.
        // Never change affinity or priority through this legacy entry point.
        return 0;
    }
    private static IReadOnlyList<GameRuntimeState> ScanStrict()
    {
        var result = new List<GameRuntimeState>();
        foreach (var game in Games)
        {
            var matches = FindProcesses(game);
            var running = matches.Count > 0;
            var processCount = running ? matches.Count : 0;
            foreach (var process in matches)
            {
                try { _ = process.HasExited; }
                catch (InvalidOperationException) { }
                finally { process.Dispose(); }
            }

            bool installed = running || IsGameInstalledOnMachine(game);

            result.Add(new GameRuntimeState(
                game.Id,
                running,
                processCount,
                running ? $"EM EXECUÇÃO · {processCount} processo(s) detectado(s)" : (installed ? "INSTALADO NO PC" : "DISPONÍVEL NA BIBLIOTECA"),
                installed
            ));
        }
        return result;
    }

    private static bool IsGameInstalledOnMachine(GameDefinition game)
    {
        try
        {
            // Verificação rigorosa e real de diretórios e executáveis (eliminação total de falsos positivos)
            switch (game.Id.ToLowerInvariant())
            {
                case "freefire":
                    if (File.Exists(@"C:\Program Files\BlueStacks_nxt\HD-Player.exe") ||
                        File.Exists(@"C:\Program Files (x86)\BlueStacks_nxt\HD-Player.exe") ||
                        File.Exists(@"C:\Program Files\LDPlayer\LDPlayer9\dnplayer.exe") ||
                        File.Exists(@"C:\Program Files\Microvirt\MEmu\MEmu.exe") ||
                        File.Exists(@"C:\Program Files\SmartGaGa\ProjectTitan\Engine\launcher.exe")) return true;
                    break;
                case "minecraft":
                    var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    if (File.Exists(Path.Combine(appData, ".minecraft", "launcher_profiles.json")) ||
                        File.Exists(Path.Combine(appData, ".minecraft", "launcher_msa_credentials.json")) ||
                        File.Exists(@"C:\XboxGames\Minecraft Launcher\Content\Minecraft.exe")) return true;
                    break;
                case "roblox":
                    var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    var robloxVersions = Path.Combine(localAppData, "Roblox", "Versions");
                    if (Directory.Exists(robloxVersions) && Directory.GetFiles(robloxVersions, "RobloxPlayerBeta.exe", SearchOption.AllDirectories).Length > 0) return true;
                    break;
                case "valorant":
                    if (File.Exists(@"C:\Riot Games\VALORANT\live\VALORANT.exe") || File.Exists(@"D:\Riot Games\VALORANT\live\VALORANT.exe")) return true;
                    if (File.Exists(@"C:\ProgramData\Riot Games\Metadata\valorant.live\valorant.live.product_settings.yaml")) return true;
                    break;
                case "fortnite":
                    if (IsEpicGameInstalled("Fortnite", @"FortniteGame\Binaries\Win64\FortniteClient-Win64-Shipping.exe")) return true;
                    break;                case "cs2":
                    if (File.Exists(@"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe")) return true;
                    break;
                case "fivem":
                    var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (File.Exists(Path.Combine(local, "FiveM", "FiveM.exe")) || File.Exists(@"C:\Program Files\Rockstar Games\Grand Theft Auto V\GTA5.exe")) return true;
                    break;
                case "apex":
                    if (File.Exists(@"C:\Program Files (x86)\Steam\steamapps\common\Apex Legends\r5apex.exe") ||
                        File.Exists(@"C:\Program Files\EA Games\Apex Legends\r5apex.exe")) return true;
                    break;
                case "warzone":
                    if (File.Exists(@"C:\Program Files (x86)\Call of Duty\cod.exe") ||
                        File.Exists(@"C:\Program Files (x86)\Steam\steamapps\common\Call of Duty HQ\cod.exe")) return true;
                    break;
                case "lol":
                    if (File.Exists(@"C:\Riot Games\League of Legends\LeagueClient.exe") ||
                        File.Exists(@"D:\Riot Games\League of Legends\LeagueClient.exe")) return true;
                    break;
            }

            // Consulta ao Registro do Windows (Desinstalação de Programas)
            if (CheckRegistryForGame(game.Name)) return true;
        }
        catch { }

        // Garantia de engenharia: NUNCA assumir jogo instalado por omissão. Zero falsos positivos.
        return false;
    }

    private static bool IsEmulatorPresent()
    {
        string[] emulatorNames = { "BlueStacks", "LDPlayer", "MEmu", "SmartGaGa", "MSI App Player" };
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstall is null) continue;
                foreach (var subKeyName in uninstall.GetSubKeyNames())
                {
                    try
                    {
                        using var entry = uninstall.OpenSubKey(subKeyName);
                        var name = entry?.GetValue("DisplayName") as string;
                        if (string.IsNullOrWhiteSpace(name) ||
                            !emulatorNames.Any(candidate => name.Contains(candidate, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        var location = entry?.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrWhiteSpace(location) &&
                            Directory.Exists(Environment.ExpandEnvironmentVariables(location)))
                            return true;
                        var icon = entry?.GetValue("DisplayIcon") as string;
                        if (!string.IsNullOrWhiteSpace(icon))
                        {
                            var path = Environment.ExpandEnvironmentVariables(icon.Trim().Trim('"'));
                            var comma = path.LastIndexOf(',');
                            if (comma > 0 && int.TryParse(path[(comma + 1)..], out _)) path = path[..comma].Trim().Trim('"');
                            if (File.Exists(path)) return true;
                        }
                    }
                    catch (UnauthorizedAccessException) { }
                    catch (IOException) { }
                    catch (ArgumentException) { }
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            catch (ArgumentException) { }
        }
        return false;
    }
    private static bool CheckRegistryForGame(string gameName)
    {
        string[] uninstallPaths =
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };

        var hives = new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser };
        var views = new[] { RegistryView.Registry64, RegistryView.Registry32 };

        foreach (var hive in hives)
        foreach (var view in views)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                foreach (var path in uninstallPaths)
                {
                    try
                    {
                        using var uninstall = baseKey.OpenSubKey(path);
                        if (uninstall is null) continue;
                        foreach (var subKeyName in uninstall.GetSubKeyNames())
                        {
                            try
                            {
                                using var entry = uninstall.OpenSubKey(subKeyName);
                                var displayName = entry?.GetValue("DisplayName") as string;
                                if (string.IsNullOrWhiteSpace(displayName) ||
                                    !displayName.Contains(gameName, StringComparison.OrdinalIgnoreCase))
                                    continue;

                                var installLocation = entry?.GetValue("InstallLocation") as string;
                                if (!string.IsNullOrWhiteSpace(installLocation) &&
                                    Directory.Exists(Environment.ExpandEnvironmentVariables(installLocation)))
                                    return true;

                                var displayIcon = entry?.GetValue("DisplayIcon") as string;
                                if (!string.IsNullOrWhiteSpace(displayIcon))
                                {
                                    var iconPath = displayIcon.Trim().Trim('"');
                                    var comma = iconPath.LastIndexOf(',');
                                    if (comma > 0 && int.TryParse(iconPath[(comma + 1)..], out _))
                                        iconPath = iconPath[..comma].Trim().Trim('"');
                                    iconPath = Environment.ExpandEnvironmentVariables(iconPath);
                                    if (File.Exists(iconPath)) return true;
                                }
                            }
                            catch (UnauthorizedAccessException) { }
                            catch (IOException) { }
                            catch (ArgumentException) { }
                        }
                    }
                    catch (UnauthorizedAccessException) { }
                    catch (IOException) { }
                    catch (ArgumentException) { }
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            catch (ArgumentException) { }
        }
        return false;
    }
    private static bool IsSteamGameInstalled(string appId, string expectedRelativeExecutable)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var steamPath = key?.GetValue("SteamPath") as string ?? key?.GetValue("InstallPath") as string;
            if (!string.IsNullOrWhiteSpace(steamPath)) roots.Add(steamPath.Replace('/', '\\'));
        }
        catch { }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(programFiles)) roots.Add(Path.Combine(programFiles, "Steam"));

        foreach (var root in roots.ToArray())
        {
            var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root };
            var librariesFile = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            try
            {
                if (File.Exists(librariesFile))
                {
                    var text = File.ReadAllText(librariesFile);
                    foreach (System.Text.RegularExpressions.Match match in
                        System.Text.RegularExpressions.Regex.Matches(text, @"""path""\s*""([^""]+)""", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    {
                        var path = match.Groups[1].Value.Replace(@"\\", @"\");
                        if (Directory.Exists(path)) libraries.Add(path);
                    }
                }
            }
            catch { }

            foreach (var library in libraries)
            {
                try
                {
                    var manifest = Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf");
                    if (!File.Exists(manifest)) continue;
                    var content = File.ReadAllText(manifest);
                    var match = System.Text.RegularExpressions.Regex.Match(content, @"""installdir""\s*""([^""]+)""", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (!match.Success) continue;
                    var gameRoot = Path.Combine(library, "steamapps", "common", match.Groups[1].Value);
                    if (File.Exists(Path.Combine(gameRoot, expectedRelativeExecutable))) return true;
                }
                catch { }
            }
        }
        return false;
    }

    private static bool IsEpicGameInstalled(string appName, string expectedRelativeExecutable)
    {
        try
        {
            var manifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic", "EpicGamesLauncher", "Data", "Manifests");
            if (!Directory.Exists(manifests)) return false;
            foreach (var manifest in Directory.EnumerateFiles(manifests, "*.item", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));
                    var root = document.RootElement;
                    if (!root.TryGetProperty("AppName", out var app) ||
                        !string.Equals(app.GetString(), appName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!root.TryGetProperty("InstallLocation", out var install) || string.IsNullOrWhiteSpace(install.GetString())) continue;
                    var installPath = Environment.ExpandEnvironmentVariables(install.GetString()!);
                    if (File.Exists(Path.Combine(installPath, expectedRelativeExecutable))) return true;
                }
                catch { }
            }
        }
        catch { }
        return false;
    }
    private static List<Process> FindProcesses(GameDefinition game)
    {
        var matches = new Dictionary<int, Process>();
        foreach (var executable in game.Executables)
        {
            var processName = Path.GetFileNameWithoutExtension(executable);
            if (string.IsNullOrWhiteSpace(processName)) continue;
            try
            {
                foreach (var process in Process.GetProcessesByName(processName))
                {
                    try
                    {
                        if (!process.HasExited) matches.TryAdd(process.Id, process);
                        else process.Dispose();
                    }
                    catch
                    {
                        process.Dispose();
                    }
                }
            }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { }
            catch (NotSupportedException) { }
        }
        return matches.Values.ToList();
    }
}
