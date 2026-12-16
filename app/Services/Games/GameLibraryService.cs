using System.IO;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>Por onde um jogo encontrado pode ser iniciado.</summary>
/// <param name="ButtonLabel">O texto do botão, que diz quem vai abrir o jogo.</param>
/// <param name="Target">Um executável, ou um destino do shell quando <paramref name="ShellTarget"/> é verdadeiro.</param>
public sealed record GameLaunch(string ButtonLabel, string Target, string? Arguments, bool ShellTarget);

/// <summary>A prova de que um jogo está neste PC.</summary>
/// <param name="Evidence">O que foi encontrado, pronto para a tela: "Instalado pela Steam", "Encontrado no menu Iniciar".</param>
/// <param name="Location">A pasta do jogo, quando a origem a informa.</param>
/// <param name="Launch">Nulo quando o jogo está instalado mas o programa que o abre não foi encontrado.</param>
public sealed record GameInstall(string Evidence, string? Location, GameLaunch? Launch);

/// <summary>Um jogo do catálogo e o que foi encontrado dele neste PC.</summary>
/// <param name="StartMenuUnread">
/// Verdadeiro quando o jogo não foi encontrado e o menu Iniciar, onde ele ainda poderia estar, não
/// pôde ser lido: a falta do jogo não está provada.
/// </param>
public sealed record GameScanEntry(GameDefinition Game, GameInstall? Install, bool StartMenuUnread = false);

/// <summary>
/// Diz quais jogos do <see cref="GameCatalog"/> estão neste PC e por onde iniciar cada um.
///
/// Um jogo só conta como instalado quando há prova no disco: o manifesto da Steam, o manifesto do
/// Epic Games Launcher, os metadados do Riot Client, um atalho no menu Iniciar ou o executável num
/// caminho conhecido. O botão de iniciar só existe quando o programa que abre o jogo também foi
/// encontrado.
/// </summary>
public sealed class GameLibraryService
{
    private readonly Func<GameEnvironment> _environment;
    private readonly Func<StartMenuRead> _startMenu;
    private readonly Func<string, bool> _protocolRegistered;

    public GameLibraryService()
        : this(GameEnvironment.Current, StartMenuApps.ReadAll, IsProtocolRegistered)
    {
    }

    /// <summary>Para testes: as pastas, o menu Iniciar e os protocolos vêm de quem chama.</summary>
    public GameLibraryService(
        Func<GameEnvironment> environment,
        Func<StartMenuRead> startMenu,
        Func<string, bool> protocolRegistered)
    {
        _environment = environment;
        _startMenu = startMenu;
        _protocolRegistered = protocolRegistered;
    }

    /// <summary>Procura todos os jogos do catálogo. Lê arquivos, o Registro e o menu Iniciar.</summary>
    public Task<IReadOnlyList<GameScanEntry>> ScanAsync(CancellationToken cancellationToken = default) =>
        Task.Run(Scan, cancellationToken);

    public IReadOnlyList<GameScanEntry> Scan()
    {
        var environment = _environment();
        // O menu Iniciar só é lido se algum jogo precisar dele, e uma vez só.
        var startMenu = new Lazy<StartMenuRead>(_startMenu);

        return GameCatalog.Library
            .Select(game =>
            {
                var install = FindInstall(game, environment, startMenu);
                // Sem a instalação, todas as provas foram tentadas, e a do menu Iniciar já leu o menu.
                var startMenuUnread = install is null && game.Probes.Any(probe => probe is StartMenuProbe) && !startMenu.Value.Complete;
                return new GameScanEntry(game, install, startMenuUnread);
            })
            .ToList();
    }

    /// <summary>Inicia o jogo sem os privilégios de administrador do Aetheris.</summary>
    public static LaunchOutcome Launch(GameLaunch launch) => launch.ShellTarget
        ? UnelevatedLauncher.OpenShellTarget(launch.Target)
        : UnelevatedLauncher.Start(launch.Target, launch.Arguments);

    private GameInstall? FindInstall(GameDefinition game, GameEnvironment environment, Lazy<StartMenuRead> startMenu)
    {
        foreach (var probe in game.Probes)
        {
            var install = probe switch
            {
                SteamProbe steam => FindOnSteam(steam, environment),
                EpicProbe epic => FindOnEpic(epic, environment),
                RiotProbe riot => FindOnRiot(riot, environment),
                StartMenuProbe menu => FindOnStartMenu(menu, game, startMenu.Value.Apps),
                FileProbe file => FindFile(file, environment),
                _ => null
            };
            if (install is not null) return install;
        }

        return null;
    }

    private GameInstall? FindOnSteam(SteamProbe probe, GameEnvironment environment)
    {
        var folder = SteamLibrary.FindInstallDir(environment.SteamRoots, probe.AppId);
        if (folder is null) return null;

        var launch = _protocolRegistered("steam")
            ? new GameLaunch("Iniciar pela Steam", $"steam://rungameid/{probe.AppId}", null, ShellTarget: true)
            : null;
        return new GameInstall("Instalado pela Steam", folder, launch);
    }

    private GameInstall? FindOnEpic(EpicProbe probe, GameEnvironment environment)
    {
        var install = EpicLibrary.Find(environment.ProgramData, probe.AppName);
        if (install is null) return null;

        var launch = _protocolRegistered("com.epicgames.launcher")
            ? new GameLaunch("Iniciar pela Epic Games", install.LaunchUri, null, ShellTarget: true)
            : null;
        return new GameInstall("Instalado pela Epic Games", install.InstallLocation, launch);
    }

    private static GameInstall? FindOnRiot(RiotProbe probe, GameEnvironment environment)
    {
        var product = RiotInstalls.FindProduct(environment.ProgramData, probe.Product);
        if (product is null) return null;

        // São os argumentos dos atalhos que o próprio Riot Client cria.
        var launch = RiotInstalls.FindClient(environment.ProgramData) is { } client
            ? new GameLaunch("Iniciar pelo Riot Client", client, $"--launch-product={probe.Product} --launch-patchline=live", ShellTarget: false)
            : null;
        return new GameInstall("Instalado pelo Riot Client", product.InstallLocation, launch);
    }

    private static GameInstall? FindOnStartMenu(StartMenuProbe probe, GameDefinition game, IReadOnlyList<StartMenuApp> apps)
    {
        foreach (var name in probe.Names)
        {
            var app = apps.FirstOrDefault(candidate => candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (app is null) continue;

            var target = @"shell:AppsFolder\" + app.AppId;
            return game.RunsInEmulator
                ? new GameInstall($"{app.Name} encontrado no menu Iniciar", null, new GameLaunch($"Abrir o {app.Name}", target, null, ShellTarget: true))
                : new GameInstall("Encontrado no menu Iniciar", null, new GameLaunch("Iniciar", target, null, ShellTarget: true));
        }

        return null;
    }

    private static GameInstall? FindFile(FileProbe probe, GameEnvironment environment)
    {
        var path = probe.Path(environment);
        return File.Exists(path)
            ? new GameInstall("Instalado", Path.GetDirectoryName(path), new GameLaunch("Iniciar", path, null, ShellTarget: false))
            : null;
    }

    /// <summary>Um protocolo como <c>steam</c> está registrado quando a chave dele tem o valor "URL Protocol".</summary>
    public static bool IsProtocolRegistered(string scheme)
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(scheme);
            return key?.GetValue("URL Protocol") is not null;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
