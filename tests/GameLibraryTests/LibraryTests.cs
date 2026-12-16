using System.Text.Json;
using DlrowOptimizer;

/// <summary>
/// A detecção de instalações, com pastas temporárias no lugar das lojas: o que conta como prova
/// de que um jogo está no PC e por onde ele é iniciado.
/// </summary>
internal static class LibraryTests
{
    public static void Run(TestRun run)
    {
        Catalog(run);
        Steam(run);
        Epic(run);
        Riot(run);
        StartMenu(run);
    }

    private static void Catalog(TestRun run)
    {
        run.Check("Catálogo: dez jogos, sem identificador nem nome de processo repetido", () =>
        {
            Expect.Equal(10, GameCatalog.Library.Count, "jogos da tela");
            Expect.Equal(GameCatalog.Library.Count, GameCatalog.Library.Select(game => game.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "identificadores distintos");

            var processNames = GameCatalog.Library.SelectMany(game => game.ProcessNames)
                .Concat(GameCatalog.AlsoWatched.SelectMany(game => game.ProcessNames))
                .ToList();
            var repeated = processNames.GroupBy(name => name, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1).Select(group => group.Key).ToList();
            Expect.True(repeated.Count == 0, "processo em mais de um jogo: " + string.Join(", ", repeated));
            Expect.True(processNames.All(name => !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)), "nome de processo com .exe");

            foreach (var game in GameCatalog.Library)
            {
                Expect.True(game.ProcessNames.Count > 0, $"{game.Id} sem processo");
                Expect.True(game.Probes.Count > 0, $"{game.Id} sem forma de ser encontrado");
                if (game.Config is not { } config) continue;
                Expect.True(config.Settings.Count > 0, $"{game.Id} tem arquivo mas nenhuma linha conhecida");
                Expect.Equal(config.Settings.Count, config.Settings.Select(setting => setting.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count(), $"linhas distintas de {game.Id}");
            }

            Expect.True(ReferenceEquals(GameFixture.Game("cs2"), GameFixture.Game("CS2")), "a busca por identificador diferencia maiúsculas");
        });

        run.Check("Catálogo: a frase dos jogos acompanhados cita todos, com o emulador no lugar do Free Fire", () =>
        {
            var sentence = GameCatalog.WatchedNamesSentence;
            Expect.True(sentence.StartsWith("Free Fire no emulador Android, Valorant, ", StringComparison.Ordinal), sentence);
            Expect.True(sentence.EndsWith(", Battlefield 2042 e Rust.", StringComparison.Ordinal), sentence);
            foreach (var name in GameCatalog.Library.Select(game => game.Name).Concat(GameCatalog.AlsoWatched.Select(game => game.Name)))
                Expect.True(sentence.Contains(name, StringComparison.Ordinal), $"a frase não cita {name}");
        });

        run.Check("PC sem loja nem atalho: nenhum jogo é dado como instalado, e o menu Iniciar é lido uma vez", () =>
        {
            using var fixture = new GameFixture();
            var startMenuReads = 0;
            var library = new GameLibraryService(() => fixture.Folders, () =>
            {
                startMenuReads++;
                return new StartMenuRead([], Complete: true);
            }, _ => true);

            var scan = library.Scan();
            Expect.Lines(scan.Select(entry => entry.Game.Id).ToList(), GameCatalog.Library.Select(game => game.Id).ToArray());
            Expect.True(scan.All(entry => entry.Install is null), "jogo instalado num PC vazio: " + string.Join(", ", scan.Where(entry => entry.Install is not null).Select(entry => entry.Game.Id)));
            Expect.True(scan.All(entry => !entry.StartMenuUnread), "o menu Iniciar lido por inteiro veio como não lido");
            Expect.Equal(1, startMenuReads, "leituras do menu Iniciar");
        });

        run.Check("Menu Iniciar que não pôde ser lido: o jogo que só ele mostraria não é dado como ausente", () =>
        {
            using var fixture = new GameFixture();
            InstallOnSteam(fixture.SteamRoot, 730, "Counter-Strike Global Offensive");
            var library = new GameLibraryService(() => fixture.Folders, () => new StartMenuRead([], Complete: false), _ => true);

            var scan = library.Scan();
            Expect.True(scan.Single(entry => entry.Game.Id == "Roblox") is { Install: null, StartMenuUnread: true }, "Roblox, que só o menu Iniciar mostra");
            Expect.True(scan.Single(entry => entry.Game.Id == "Apex") is { Install: null, StartMenuUnread: true }, "Apex, que a Steam não tem e o menu Iniciar poderia mostrar");
            Expect.True(scan.Single(entry => entry.Game.Id == "CS2") is { Install: not null, StartMenuUnread: false }, "Counter-Strike 2, que a Steam prova sem o menu Iniciar");
        });

        run.Check("FiveM: o executável na pasta do usuário prova a instalação e é o que o botão abre", () =>
        {
            using var fixture = new GameFixture();
            var executable = GameFixture.Write(Path.Combine(fixture.Folders.LocalAppData, "FiveM", "FiveM.exe"), "MZ");

            var install = Find(fixture.Library(), "FiveM");
            Expect.Equal("Instalado", install.Evidence, "prova");
            Expect.Equal(Path.GetDirectoryName(executable), install.Location, "pasta");
            Expect.Equal(new GameLaunch("Iniciar", executable, null, ShellTarget: false), install.Launch, "início");
        });
    }

    private static void Steam(TestRun run)
    {
        run.Check("Steam: o manifesto e a pasta do jogo provam a instalação", () =>
        {
            using var fixture = new GameFixture();
            var folder = InstallOnSteam(fixture.SteamRoot, 730, "Counter-Strike Global Offensive");

            var install = Find(fixture.Library(), "CS2");
            Expect.Equal("Instalado pela Steam", install.Evidence, "prova");
            Expect.Equal(folder, install.Location, "pasta");
            Expect.Equal(new GameLaunch("Iniciar pela Steam", "steam://rungameid/730", null, ShellTarget: true), install.Launch, "início");
        });

        run.Check("Steam: manifesto que sobrou de uma desinstalação não conta", () =>
        {
            using var fixture = new GameFixture();
            Directory.Delete(InstallOnSteam(fixture.SteamRoot, 730, "Counter-Strike Global Offensive"));

            Expect.True(Scan(fixture.Library(), "CS2").Install is null, "o jogo veio como instalado sem a pasta dele");
        });

        run.Check("Steam: jogo numa biblioteca extra, listada em libraryfolders.vdf", () =>
        {
            using var fixture = new GameFixture();
            var extra = fixture.Folder("biblioteca-extra");
            var folder = InstallOnSteam(extra, 1172470, "Apex Legends");
            // A Steam escreve o caminho com a barra invertida dobrada.
            GameFixture.Write(Path.Combine(fixture.SteamRoot, "steamapps", "libraryfolders.vdf"),
                "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"" + fixture.SteamRoot.Replace(@"\", @"\\") + "\"\n\t}\n" +
                "\t\"1\"\n\t{\n\t\t\"path\"\t\t\"" + extra.Replace(@"\", @"\\") + "\"\n\t}\n}\n");

            var install = Find(fixture.Library(), "Apex");
            Expect.Equal("Instalado pela Steam", install.Evidence, "prova");
            Expect.Equal(folder, install.Location, "pasta");
        });

        run.Check("Steam: sem o endereço steam:// registrado o jogo aparece instalado, sem botão de iniciar", () =>
        {
            using var fixture = new GameFixture();
            InstallOnSteam(fixture.SteamRoot, 730, "Counter-Strike Global Offensive");

            var install = Find(fixture.Library(protocols: false), "CS2");
            Expect.Equal("Instalado pela Steam", install.Evidence, "prova");
            Expect.True(install.Launch is null, "há botão de iniciar sem a Steam para abrir o jogo");
        });

        run.Check("A primeira prova encontrada vale: a Steam antes do menu Iniciar", () =>
        {
            using var fixture = new GameFixture();
            InstallOnSteam(fixture.SteamRoot, 1172470, "Apex Legends");

            var install = Find(fixture.Library([new StartMenuApp("Apex Legends", "apex-no-menu")]), "Apex");
            Expect.Equal("Instalado pela Steam", install.Evidence, "prova");
        });

        run.Check("Sem a prova da loja, o atalho do menu Iniciar ainda encontra o jogo", () =>
        {
            using var fixture = new GameFixture();

            var install = Find(fixture.Library([new StartMenuApp("Apex Legends", "apex-no-menu")]), "Apex");
            Expect.Equal("Encontrado no menu Iniciar", install.Evidence, "prova");
            Expect.True(install.Location is null, "o menu Iniciar não informa pasta");
            Expect.Equal(new GameLaunch("Iniciar", @"shell:AppsFolder\apex-no-menu", null, ShellTarget: true), install.Launch, "início");
        });
    }

    private static void Epic(TestRun run)
    {
        run.Check("Epic: o manifesto .item dá a pasta e o endereço de início", () =>
        {
            using var fixture = new GameFixture();
            var folder = fixture.Folder("jogos", "Fortnite");
            WriteEpicManifest(fixture, "quebrado", "{ isto não é JSON");
            WriteEpicManifest(fixture, "outro", EpicManifest("Rocket", fixture.Folder("jogos", "Rocket"), "ns", "item"));
            WriteEpicManifest(fixture, "fortnite", EpicManifest("Fortnite", folder, "fn", "4fe75bbc5a674f4f9b356b5c90567da5"));

            var install = Find(fixture.Library(), "Fortnite");
            Expect.Equal("Instalado pela Epic Games", install.Evidence, "prova");
            Expect.Equal(folder, install.Location, "pasta");
            Expect.Equal(
                new GameLaunch("Iniciar pela Epic Games", "com.epicgames.launcher://apps/fn%3A4fe75bbc5a674f4f9b356b5c90567da5%3AFortnite?action=launch&silent=true", null, ShellTarget: true),
                install.Launch, "início");
        });

        run.Check("Epic: manifesto de outro jogo, ou de pasta apagada, não conta", () =>
        {
            using var fixture = new GameFixture();
            WriteEpicManifest(fixture, "outro", EpicManifest("Rocket", fixture.Folder("jogos", "Rocket"), "ns", "item"));
            WriteEpicManifest(fixture, "fortnite", EpicManifest("Fortnite", Path.Combine(fixture.Root, "jogos", "apagado"), "fn", "item"));

            Expect.True(Scan(fixture.Library(), "Fortnite").Install is null, "o jogo veio como instalado");
        });

        run.Check("Epic: sem o Epic Games Launcher o jogo aparece instalado, sem botão de iniciar", () =>
        {
            using var fixture = new GameFixture();
            WriteEpicManifest(fixture, "fortnite", EpicManifest("Fortnite", fixture.Folder("jogos", "Fortnite"), "fn", "item"));

            var install = Find(fixture.Library(protocols: false), "Fortnite");
            Expect.True(install.Launch is null, "há botão de iniciar sem o launcher");
        });

        run.Check("Epic: manifesto antigo, sem os identificadores do catálogo, inicia pelo nome do aplicativo", () =>
        {
            Expect.Equal("com.epicgames.launcher://apps/Fortnite?action=launch&silent=true", new EpicInstall("Fortnite", "pasta", null, null).LaunchUri, "endereço");
        });
    }

    private static void Riot(TestRun run)
    {
        // O Riot Client grava os caminhos com a barra comum; o Aetheris os converte para a do Windows.
        if (!OperatingSystem.IsWindows())
        {
            run.Skip("Riot: metadados, Riot Client e pasta apagada", "os caminhos gravados pelo Riot Client só valem no Windows");
            return;
        }

        run.Check("Riot: os metadados provam a instalação e o Riot Client inicia o jogo", () =>
        {
            using var fixture = new GameFixture();
            var folder = fixture.Folder("Riot Games", "VALORANT", "live");
            var client = GameFixture.Write(Path.Combine(fixture.Root, "Riot Games", "Riot Client", "RiotClientServices.exe"), "MZ");
            WriteRiotProduct(fixture, "valorant", folder);
            WriteRiotClient(fixture, client);

            var install = Find(fixture.Library(), "Valorant");
            Expect.Equal("Instalado pelo Riot Client", install.Evidence, "prova");
            Expect.Equal(folder, install.Location, "pasta");
            Expect.Equal(new GameLaunch("Iniciar pelo Riot Client", client, "--launch-product=valorant --launch-patchline=live", ShellTarget: false), install.Launch, "início");
        });

        run.Check("Riot: cada jogo tem o próprio produto", () =>
        {
            using var fixture = new GameFixture();
            WriteRiotProduct(fixture, "league_of_legends", fixture.Folder("Riot Games", "League of Legends"));

            var library = fixture.Library();
            Expect.True(Scan(library, "Valorant").Install is null, "o Valorant veio como instalado pelos metadados do League of Legends");
            var install = Find(library, "LoL");
            Expect.Equal("Instalado pelo Riot Client", install.Evidence, "prova");
            Expect.True(install.Launch is null, "há botão de iniciar sem o Riot Client");
        });

        run.Check("Riot: metadados que apontam para uma pasta apagada não contam", () =>
        {
            using var fixture = new GameFixture();
            WriteRiotProduct(fixture, "valorant", Path.Combine(fixture.Root, "Riot Games", "apagado"));

            Expect.True(Scan(fixture.Library(), "Valorant").Install is null, "o jogo veio como instalado");
        });

        run.Check("Riot: o Riot Client registrado mas apagado não vira botão", () =>
        {
            using var fixture = new GameFixture();
            WriteRiotProduct(fixture, "valorant", fixture.Folder("Riot Games", "VALORANT", "live"));
            WriteRiotClient(fixture, Path.Combine(fixture.Root, "Riot Games", "Riot Client", "RiotClientServices.exe"));

            Expect.True(Find(fixture.Library(), "Valorant").Launch is null, "há botão de iniciar para um Riot Client que não existe");
        });
    }

    private static void StartMenu(TestRun run)
    {
        run.Check("Menu Iniciar: vale o nome exato, na ordem de preferência do catálogo", () =>
        {
            using var fixture = new GameFixture();
            StartMenuApp[] apps = [new("Roblox Studio", "estudio"), new("Roblox", "antigo"), new("roblox player", "jogador")];

            var install = Find(fixture.Library(apps), "Roblox");
            Expect.Equal(@"shell:AppsFolder\jogador", install.Launch?.Target, "atalho escolhido");
            Expect.True(Scan(fixture.Library([apps[0]]), "Roblox").Install is null, "o Roblox Studio foi tomado pelo jogo");
        });

        run.Check("Free Fire: a prova é o emulador, e o botão diz qual emulador abre", () =>
        {
            using var fixture = new GameFixture();
            StartMenuApp[] apps = [new("LDPlayer9", "ld"), new("BlueStacks 5", "bluestacks")];

            var install = Find(fixture.Library(apps), "FreeFire");
            Expect.Equal("BlueStacks 5 encontrado no menu Iniciar", install.Evidence, "prova");
            Expect.Equal(new GameLaunch("Abrir o BlueStacks 5", @"shell:AppsFolder\bluestacks", null, ShellTarget: true), install.Launch, "início");
        });
    }

    private static GameScanEntry Scan(GameLibraryService library, string id) =>
        library.Scan().Single(entry => entry.Game.Id == id);

    private static GameInstall Find(GameLibraryService library, string id) =>
        Scan(library, id).Install ?? throw new InvalidOperationException($"{id} não foi encontrado");

    /// <summary>Monta o manifesto e a pasta de um jogo numa biblioteca da Steam. Devolve a pasta.</summary>
    private static string InstallOnSteam(string library, int appId, string installDir)
    {
        GameFixture.Write(Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf"),
            $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{appId}\"\n\t\"installdir\"\t\t\"{installDir}\"\n\t\"StateFlags\"\t\t\"4\"\n}}\n");
        var folder = Path.Combine(library, "steamapps", "common", installDir);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static string EpicManifest(string appName, string installLocation, string catalogNamespace, string catalogItemId) =>
        JsonSerializer.Serialize(new
        {
            FormatVersion = 0,
            AppName = appName,
            InstallLocation = installLocation,
            CatalogNamespace = catalogNamespace,
            CatalogItemId = catalogItemId
        });

    private static void WriteEpicManifest(GameFixture fixture, string name, string content) =>
        GameFixture.Write(Path.Combine(fixture.Folders.ProgramData, "Epic", "EpicGamesLauncher", "Data", "Manifests", name + ".item"), content);

    private static void WriteRiotProduct(GameFixture fixture, string product, string installFolder) =>
        GameFixture.Write(
            Path.Combine(fixture.Folders.ProgramData, "Riot Games", "Metadata", product + ".live", product + ".live.product_settings.yaml"),
            "product_install_full_path: \"" + installFolder.Replace('\\', '/') + "\"\nproduct_install_root: \"C:/Riot Games\"\nsettings:\n    locale: \"pt_BR\"\n");

    private static void WriteRiotClient(GameFixture fixture, string clientPath) =>
        GameFixture.Write(
            Path.Combine(fixture.Folders.ProgramData, "Riot Games", "RiotClientInstalls.json"),
            JsonSerializer.Serialize(new { rc_default = clientPath.Replace('\\', '/'), rc_live = clientPath.Replace('\\', '/') }));
}
