using System.IO;

namespace DlrowOptimizer;

/// <summary>Os três perfis que a tela Jogos oferece para o arquivo de configuração.</summary>
public enum GameProfile
{
    Performance,
    Balanced,
    Quality
}

public enum GameSettingKind
{
    /// <summary>Liga ou desliga: 1 ou 0 nos alvos do perfil.</summary>
    Toggle,

    /// <summary>Um nível inteiro, escrito como o jogo o escreve.</summary>
    Level
}

/// <summary>
/// Uma linha do arquivo de configuração que o Aetheris sabe ler e escrever. O alvo nulo num
/// perfil quer dizer que esse perfil deixa a linha como está.
/// </summary>
/// <param name="ValueNames">Nome de cada valor, só onde o significado é certo; os outros aparecem como número.</param>
public sealed record GameSetting(
    string Key,
    string Label,
    GameSettingKind Kind,
    int? Performance,
    int? Balanced,
    int? Quality,
    IReadOnlyDictionary<int, string>? ValueNames = null)
{
    public int? Target(GameProfile profile) => profile switch
    {
        GameProfile.Performance => Performance,
        GameProfile.Balanced => Balanced,
        _ => Quality
    };
}

/// <summary>Onde fica o arquivo de configuração de um jogo e quais linhas dele o Aetheris conhece.</summary>
/// <param name="Candidates">Os arquivos que existem neste PC; o mais recente é o usado.</param>
public sealed record GameConfigSource(
    GameConfigFormat Format,
    Func<GameEnvironment, IEnumerable<string>> Candidates,
    IReadOnlyList<GameSetting> Settings);

/// <summary>Uma forma de provar que um jogo está instalado e de descobrir por onde iniciá-lo.</summary>
public abstract record GameInstallProbe;

/// <summary>O manifesto <c>appmanifest_&lt;id&gt;.acf</c> numa biblioteca da Steam.</summary>
public sealed record SteamProbe(int AppId) : GameInstallProbe;

/// <summary>O manifesto <c>.item</c> que o Epic Games Launcher grava para cada jogo instalado.</summary>
public sealed record EpicProbe(string AppName) : GameInstallProbe;

/// <summary>Os metadados do Riot Client para um produto, como <c>valorant</c>.</summary>
public sealed record RiotProbe(string Product) : GameInstallProbe;

/// <summary>Um atalho do menu Iniciar com um destes nomes exatos, na ordem de preferência.</summary>
public sealed record StartMenuProbe(params string[] Names) : GameInstallProbe;

/// <summary>Um executável num caminho conhecido.</summary>
public sealed record FileProbe(Func<GameEnvironment, string> Path) : GameInstallProbe;

/// <summary>Um jogo da tela Jogos.</summary>
/// <param name="ProcessNames">
/// Nomes de processo sem ".exe". Um asterisco vale por qualquer trecho, como em <c>FiveM*GTAProcess</c>.
/// </param>
/// <param name="RunsInEmulator">O jogo roda dentro de um emulador Android; os processos e o atalho são do emulador.</param>
/// <param name="JavaCommandLineMarker">
/// Para jogos que rodam no <c>javaw.exe</c>: o trecho da linha de comando que separa o jogo de
/// qualquer outro programa em Java.
/// </param>
public sealed record GameDefinition(
    string Id,
    string Name,
    IReadOnlyList<string> ProcessNames,
    IReadOnlyList<GameInstallProbe> Probes,
    GameConfigSource? Config = null,
    bool RunsInEmulator = false,
    string? JavaCommandLineMarker = null);

/// <summary>Um jogo que o acompanhamento de Engenharia Pro reconhece, mas que não tem tela própria.</summary>
public sealed record WatchedGame(string Name, IReadOnlyList<string> ProcessNames);

/// <summary>
/// A lista única de jogos do Aetheris. A tela Jogos usa <see cref="Library"/>; o acompanhamento de
/// Engenharia Pro reconhece esses e os de <see cref="AlsoWatched"/>.
/// </summary>
public static class GameCatalog
{
    private static readonly IReadOnlyDictionary<int, string> OnOffFeminine =
        new Dictionary<int, string> { [0] = "Desligada", [1] = "Ligada" };

    private static readonly GameSetting UnrealVSync =
        new("bUseVSync", "Sincronização vertical", GameSettingKind.Toggle, 0, 0, 1, OnOffFeminine);

    public static IReadOnlyList<GameDefinition> Library { get; } =
    [
        new("FreeFire", "Free Fire",
            ["HD-Player", "dnplayer", "LdVBoxHeadless", "Ld9BoxHeadless", "MEmu", "MEmuHeadless", "Nox", "NoxVMHandle", "AndroidEmulatorEn", "AndroidEmulatorEx"],
            [new StartMenuProbe("BlueStacks 5", "BlueStacks X", "BlueStacks", "MSI App Player", "LDPlayer9", "LDPlayer", "MEmu", "GameLoop", "Gameloop", "Nox", "NoxPlayer")],
            RunsInEmulator: true),

        new("Valorant", "Valorant",
            ["VALORANT-Win64-Shipping"],
            [new RiotProbe("valorant"), new StartMenuProbe("VALORANT")],
            new GameConfigSource(
                GameConfigFormat.Ini,
                environment => FindFiles(Path.Combine(environment.LocalAppData, "VALORANT", "Saved", "Config"), "GameUserSettings.ini"),
                [UnrealVSync])),

        new("Roblox", "Roblox",
            ["RobloxPlayerBeta"],
            [new StartMenuProbe("Roblox Player", "Roblox")]),

        new("CS2", "Counter-Strike 2",
            ["cs2"],
            [new SteamProbe(730)],
            new GameConfigSource(
                GameConfigFormat.KeyValues,
                environment => SteamLibrary.FindUserFiles(environment.SteamRoots, 730, Path.Combine("local", "cfg", "cs2_video.txt")),
                [
                    new("setting.mat_vsync", "Sincronização vertical", GameSettingKind.Toggle, 0, 0, 1, OnOffFeminine),
                    new("setting.videocfg_shadow_quality", "Qualidade das sombras", GameSettingKind.Level, 0, 1, 2),
                    new("setting.videocfg_particle_detail", "Detalhe das partículas", GameSettingKind.Level, 0, 1, 2),
                    new("setting.shaderquality", "Detalhe dos shaders", GameSettingKind.Level, 0, 0, 1)
                ])),

        new("Minecraft", "Minecraft",
            ["Minecraft.Windows"],
            [new StartMenuProbe("Minecraft Launcher", "Minecraft for Windows", "Minecraft")],
            new GameConfigSource(
                GameConfigFormat.Options,
                environment => Existing(Path.Combine(environment.RoamingAppData, ".minecraft", "options.txt")),
                [
                    new("enableVsync", "Sincronização vertical", GameSettingKind.Toggle, 0, 0, 1, OnOffFeminine),
                    new("entityShadows", "Sombras das entidades", GameSettingKind.Toggle, 0, 1, 1,
                        new Dictionary<int, string> { [0] = "Desligadas", [1] = "Ligadas" }),
                    new("particles", "Partículas", GameSettingKind.Level, 2, 1, 0,
                        new Dictionary<int, string> { [0] = "Todas", [1] = "Reduzidas", [2] = "Mínimas" })
                ]),
            JavaCommandLineMarker: "minecraft"),

        new("Fortnite", "Fortnite",
            ["FortniteClient-Win64-Shipping"],
            [new EpicProbe("Fortnite"), new StartMenuProbe("Fortnite")],
            new GameConfigSource(
                GameConfigFormat.Ini,
                environment => Existing(Path.Combine(environment.LocalAppData, "FortniteGame", "Saved", "Config", "WindowsClient", "GameUserSettings.ini")),
                [
                    UnrealVSync,
                    new("sg.ShadowQuality", "Qualidade das sombras", GameSettingKind.Level, 0, 1, 3),
                    new("sg.EffectsQuality", "Qualidade dos efeitos", GameSettingKind.Level, 0, 1, 3),
                    new("sg.PostProcessQuality", "Pós-processamento", GameSettingKind.Level, 0, 1, 3)
                ])),

        new("Apex", "Apex Legends",
            ["r5apex", "r5apex_dx12"],
            [new SteamProbe(1172470), new StartMenuProbe("Apex Legends")],
            new GameConfigSource(
                GameConfigFormat.KeyValues,
                environment => Existing(Path.Combine(environment.SavedGames, "Respawn", "Apex", "local", "videoconfig.txt")),
                [
                    new("setting.mat_vsync_mode", "Sincronização vertical", GameSettingKind.Level, 0, 0, null,
                        new Dictionary<int, string> { [0] = "Desligada" })
                ])),

        new("CallOfDuty", "Call of Duty",
            ["cod"],
            [new SteamProbe(1938090), new StartMenuProbe("Call of Duty", "Call of Duty®")]),

        new("FiveM", "FiveM",
            ["FiveM", "FiveM*GTAProcess"],
            [
                new FileProbe(environment => Path.Combine(environment.LocalAppData, "FiveM", "FiveM.exe")),
                new StartMenuProbe("FiveM")
            ]),

        new("LoL", "League of Legends",
            ["League of Legends"],
            [new RiotProbe("league_of_legends"), new StartMenuProbe("League of Legends")])
    ];

    public static IReadOnlyList<WatchedGame> AlsoWatched { get; } =
    [
        new("CS:GO", ["csgo"]),
        new("Overwatch", ["Overwatch"]),
        new("Dota 2", ["dota2"]),
        new("Rainbow Six Siege", ["RainbowSix", "RainbowSix_Vulkan"]),
        new("PUBG", ["TslGame"]),
        new("Rocket League", ["RocketLeague"]),
        new("GTA V", ["GTA5", "GTA5_Enhanced"]),
        new("Battlefield 2042", ["BF2042"]),
        new("Rust", ["RustClient"])
    ];

    /// <summary>Os nomes de todos os jogos reconhecidos, numa frase: "A, B e C."</summary>
    public static string WatchedNamesSentence
    {
        get
        {
            var names = Library
                .Select(game => game.RunsInEmulator ? $"{game.Name} no emulador Android" : game.Name)
                .Concat(AlsoWatched.Select(game => game.Name))
                .ToList();
            return string.Join(", ", names.Take(names.Count - 1)) + " e " + names[^1] + ".";
        }
    }

    public static GameDefinition? Find(string id) =>
        Library.FirstOrDefault(game => game.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> Existing(string path) => File.Exists(path) ? [path] : [];

    private static IEnumerable<string> FindFiles(string root, string fileName)
    {
        try
        {
            return Directory.Exists(root)
                ? Directory.EnumerateFiles(root, fileName, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }).ToList()
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
