using System.Text;
using DlrowOptimizer;

/// <summary>O perfil aplicado ao arquivo de configuração de um jogo: leitura, gravação, cópia e desfazer.</summary>
internal static class SettingsTests
{
    private const string FortniteOriginal =
        "[/Script/FortniteGame.FortGameUserSettings]\r\nbUseVSync=True\r\nResolutionSizeX=1920\r\n\r\n" +
        "[ScalabilityGroups]\r\nsg.ResolutionQuality=100.000000\r\nsg.ShadowQuality=3\r\nsg.EffectsQuality=2\r\nsg.PostProcessQuality=0\r\n";

    private static readonly string FortnitePerformance = FortniteOriginal
        .Replace("bUseVSync=True", "bUseVSync=False")
        .Replace("sg.ShadowQuality=3", "sg.ShadowQuality=0")
        .Replace("sg.EffectsQuality=2", "sg.EffectsQuality=0");

    private static readonly string FortniteQuality = FortniteOriginal
        .Replace("sg.EffectsQuality=2", "sg.EffectsQuality=3")
        .Replace("sg.PostProcessQuality=0", "sg.PostProcessQuality=3");

    public static void Run(TestRun run)
    {
        var fortnite = GameFixture.Game("Fortnite");

        run.Check("Jogo sem arquivo conhecido: não há o que ler", () =>
        {
            using var fixture = new GameFixture();
            Expect.Equal(GameConfigAvailability.NotSupported, fixture.Settings().Read(GameFixture.Game("Roblox"), GameProfile.Performance).Availability, "estado");
            Expect.True(!fixture.Settings().HasFile(GameFixture.Game("Roblox")), "HasFile");
        });

        run.Check("Arquivo que o jogo ainda não criou", () =>
        {
            using var fixture = new GameFixture();
            Expect.Equal(GameConfigAvailability.FileNotFound, fixture.Settings().Read(fortnite, GameProfile.Performance).Availability, "estado");
            Expect.True(!fixture.Settings().HasFile(fortnite), "HasFile");
            var result = fixture.Settings().Apply(fortnite, GameProfile.Performance, gameIsRunning: false);
            Expect.True(!result.Success, "aplicar sem arquivo veio como sucesso");
        });

        run.Check("Ler mostra o valor de agora e o do perfil, sem gravar nada", () =>
        {
            using var fixture = new GameFixture();
            var file = GameFixture.Write(fixture.FortniteConfig, FortniteOriginal);
            var before = File.ReadAllBytes(file);

            var state = fixture.Settings().Read(fortnite, GameProfile.Performance);
            Expect.Equal(GameConfigAvailability.Ready, state.Availability, "estado");
            Expect.Equal(file, state.FilePath, "arquivo");
            Expect.Lines(state.Rows.Select(row => $"{row.Label}: {row.Current} > {row.Target} ({(row.Changes ? "muda" : "igual")})").ToList(),
                "Sincronização vertical: Ligada > Desligada (muda)",
                "Qualidade das sombras: 3 > 0 (muda)",
                "Qualidade dos efeitos: 2 > 0 (muda)",
                "Pós-processamento: 0 > 0 (igual)");
            Expect.Equal(3, state.PendingChanges, "linhas que mudam");
            Expect.True(state.BackupTakenAt is null && !state.CanRestore, "há cópia sem ter havido aplicação");
            Expect.True(before.SequenceEqual(File.ReadAllBytes(file)), "a leitura alterou o arquivo");
            Expect.Equal(0, GameFixture.Backups(file).Count, "cópias");
        });

        run.Check("Aplicar troca só as linhas do perfil e guarda a cópia de antes", () =>
        {
            using var fixture = new GameFixture();
            var file = GameFixture.Write(fixture.FortniteConfig, FortniteOriginal);
            var before = File.ReadAllBytes(file);

            var result = fixture.Settings().Apply(fortnite, GameProfile.Performance, gameIsRunning: false);
            Expect.True(result.Success, result.Message);
            Expect.True(result.Message.StartsWith("3 linhas alteradas em GameUserSettings.ini", StringComparison.Ordinal), result.Message);
            Expect.Equal(FortnitePerformance, File.ReadAllText(file), "arquivo");

            var backups = GameFixture.Backups(file);
            Expect.Equal(1, backups.Count, "cópias");
            Expect.True(before.SequenceEqual(File.ReadAllBytes(backups[0])), "a cópia não é o arquivo de antes");
            Expect.True(File.Exists(backups[0] + ".sha256"), "a cópia ficou sem a soma de verificação");

            var state = fixture.Settings().Read(fortnite, GameProfile.Performance);
            Expect.Equal(0, state.PendingChanges, "linhas que ainda mudam");
            Expect.True(state.CanRestore, "não dá para desfazer");
            Expect.True(state.BackupTakenAt is { } taken && Math.Abs((DateTime.Now - taken).TotalMinutes) < 2, $"hora da cópia: {state.BackupTakenAt}");
        });

        run.Check("Aplicar o mesmo perfil de novo não grava nem cria outra cópia", () =>
        {
            using var fixture = new GameFixture();
            var file = GameFixture.Write(fixture.FortniteConfig, FortniteOriginal);
            fixture.Settings().Apply(fortnite, GameProfile.Performance, gameIsRunning: false);
            var written = File.GetLastWriteTimeUtc(file);

            var again = fixture.Settings().Apply(fortnite, GameProfile.Performance, gameIsRunning: false);
            Expect.True(again.Success && again.Message.Contains("Nada foi alterado", StringComparison.Ordinal), again.Message);
            Expect.Equal(written, File.GetLastWriteTimeUtc(file), "data de gravação");
            Expect.Equal(1, GameFixture.Backups(file).Count, "cópias");
        });

        run.Check("Desfazer devolve os bytes de antes e consome a cópia", () =>
        {
            using var fixture = new GameFixture();
            var file = GameFixture.Write(fixture.FortniteConfig, FortniteOriginal);
            var before = File.ReadAllBytes(file);
            fixture.Settings().Apply(fortnite, GameProfile.Performance, gameIsRunning: false);

            var undone = fixture.Settings().Restore(fortnite, gameIsRunning: false);
            Expect.True(undone.Success, undone.Message);
            Expect.True(before.SequenceEqual(File.ReadAllBytes(file)), "o arquivo não voltou ao que era");
            Expect.Equal(0, GameFixture.Backups(file).Count, "cópias");
            Expect.Equal(0, Directory.GetFiles(Path.GetDirectoryName(file)!, "*.sha256").Length, "somas de verificação");

            var state = fixture.Settings().Read(fortnite, GameProfile.Performance);
            Expect.True(state.BackupTakenAt is null && !state.CanRestore, "ainda há o que desfazer");
            Expect.True(!fixture.Settings().Restore(fortnite, gameIsRunning: false).Success, "desfazer sem cópia veio como sucesso");
        });

        run.Check("Duas aplicações, dois passos de desfazer", () =>
        {
            using var fixture = new GameFixture();
            var file = GameFixture.Write(fixture.FortniteConfig, FortniteOriginal);
            Expect.True(fixture.Settings().Apply(fortnite, GameProfile.Performance, gameIsRunning: false).Success, "primeira aplicação");
            // O nome da cópia guarda o momento com precisão de milissegundos.
            Thread.Sleep(30);
            var second = fixture.Settings().Apply(fortnite, GameProfile.Quality, gameIsRunning: false);
            Expect.True(second.Success && second.Message.StartsWith("4 linhas alteradas", StringComparison.Ordinal), second.Message);
            Expect.Equal(FortniteQuality, File.ReadAllText(file), "arquivo com o segundo perfil");
            Expect.Equal(2, GameFixture.Backups(file).Count, "cópias");

            Expect.True(fixture.Settings().Restore(fortnite, gameIsRunning: false).Success, "primeiro desfazer");
            Expect.Equal(FortnitePerformance, File.ReadAllText(file), "arquivo depois do primeiro desfazer");
            Expect.True(fixture.Settings().Read(fortnite, GameProfile.Performance).CanRestore, "o segundo passo não ficou disponível");

            Expect.True(fixture.Settings().Restore(fortnite, gameIsRunning: false).Success, "segundo desfazer");
            Expect.Equal(FortniteOriginal, File.ReadAllText(file), "arquivo depois do segundo desfazer");
            Expect.Equal(0, GameFixture.Backups(file).Count, "cópias");
        });

        run.Check("Com o jogo aberto nada é gravado", () =>
        {
            using var fixture = new GameFixture();
            var file = GameFixture.Write(fixture.FortniteConfig, FortniteOriginal);
            var result = fixture.Settings().Apply(fortnite, GameProfile.Performance, gameIsRunning: true);
            Expect.True(!result.Success && result.Message.StartsWith("Feche o Fortnite", StringComparison.Ordinal), result.Message);
            Expect.Equal(FortniteOriginal, File.ReadAllText(file), "arquivo");
            Expect.Equal(0, GameFixture.Backups(file).Count, "cópias");
            Expect.True(!fixture.Settings().Restore(fortnite, gameIsRunning: true).Success, "desfazer com o jogo aberto veio como sucesso");
        });

        run.Check("Arquivo somente leitura: a tela é avisada e nada é gravado", () =>
        {
            using var fixture = new GameFixture();
            var file = GameFixture.Write(fixture.FortniteConfig, FortniteOriginal);
            File.SetAttributes(file, FileAttributes.ReadOnly);

            Expect.True(fixture.Settings().Read(fortnite, GameProfile.Performance).IsReadOnly, "a leitura não viu o somente leitura");
            var result = fixture.Settings().Apply(fortnite, GameProfile.Performance, gameIsRunning: false);
            Expect.True(!result.Success && result.Message.Contains("somente leitura", StringComparison.Ordinal), result.Message);
            Expect.Equal(FortniteOriginal, File.ReadAllText(file), "arquivo");
            Expect.Equal(0, GameFixture.Backups(file).Count, "cópias");
        });

        run.Check("Um valor que o Aetheris não entende aparece como está e não é trocado", () =>
        {
            using var fixture = new GameFixture();
            var original = FortniteOriginal.Replace("sg.ShadowQuality=3", "sg.ShadowQuality=Ultra");
            var file = GameFixture.Write(fixture.FortniteConfig, original);

            var row = fixture.Settings().Read(fortnite, GameProfile.Performance).Rows.Single(row => row.Label == "Qualidade das sombras");
            Expect.True(row is { Current: "Ultra", Target: "Ultra", Changes: false }, $"linha: {row}");

            var result = fixture.Settings().Apply(fortnite, GameProfile.Performance, gameIsRunning: false);
            Expect.True(result.Success && result.Message.StartsWith("2 linhas alteradas", StringComparison.Ordinal), result.Message);
            Expect.True(File.ReadAllText(file).Contains("sg.ShadowQuality=Ultra", StringComparison.Ordinal), "o valor desconhecido foi trocado");
        });

        run.Check("UTF-8 com BOM continua UTF-8 com BOM", () =>
        {
            using var fixture = new GameFixture();
            var file = GameFixture.Write(fixture.FortniteConfig, FortniteOriginal, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            Expect.True(fixture.Settings().Apply(fortnite, GameProfile.Performance, gameIsRunning: false).Success, "aplicar");
            var bytes = File.ReadAllBytes(file);
            Expect.True(bytes is [0xEF, 0xBB, 0xBF, ..], "o BOM sumiu");
            Expect.Equal(FortnitePerformance, new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3), "texto");
        });

        run.Check("UTF-16 continua UTF-16", () =>
        {
            using var fixture = new GameFixture();
            var file = GameFixture.Write(fixture.FortniteConfig, FortniteOriginal, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
            Expect.Equal(3, fixture.Settings().Read(fortnite, GameProfile.Performance).PendingChanges, "linhas que mudam");
            Expect.True(fixture.Settings().Apply(fortnite, GameProfile.Performance, gameIsRunning: false).Success, "aplicar");
            var bytes = File.ReadAllBytes(file);
            Expect.True(bytes is [0xFF, 0xFE, ..], "o BOM de UTF-16 sumiu");
            Expect.Equal(FortnitePerformance, Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), "texto");
        });

        run.Check("Bytes que não são UTF-8 voltam para o arquivo como estavam", () =>
        {
            using var fixture = new GameFixture();
            // 0xE7 e 0xE3 são "ç" e "ã" em Latin-1 e não formam UTF-8 válido.
            var comment = new byte[] { (byte)';', (byte)' ', (byte)'a', 0xE7, 0xE3, (byte)'o', (byte)'\r', (byte)'\n' };
            Directory.CreateDirectory(Path.GetDirectoryName(fixture.FortniteConfig)!);
            File.WriteAllBytes(fixture.FortniteConfig, [.. comment, .. Encoding.ASCII.GetBytes(FortniteOriginal)]);

            Expect.True(fixture.Settings().Apply(fortnite, GameProfile.Performance, gameIsRunning: false).Success, "aplicar");
            var expected = (byte[])[.. comment, .. Encoding.ASCII.GetBytes(FortnitePerformance)];
            Expect.True(expected.SequenceEqual(File.ReadAllBytes(fixture.FortniteConfig)), "os bytes fora das linhas trocadas mudaram");
        });

        run.Check("Counter-Strike 2: entre as contas da Steam, vale o arquivo gravado por último", () =>
        {
            using var fixture = new GameFixture();
            const string video = "\"video.cfg\"\n{\n\t\"Version\"\t\t\"15\"\n\t\"setting.mat_vsync\"\t\t\"1\"\n\t\"setting.videocfg_shadow_quality\"\t\t\"2\"\n\t\"setting.videocfg_particle_detail\"\t\t\"2\"\n\t\"setting.shaderquality\"\t\t\"1\"\n}\n";
            var older = GameFixture.Write(Path.Combine(fixture.SteamRoot, "userdata", "111", "730", "local", "cfg", "cs2_video.txt"), video);
            var newer = GameFixture.Write(Path.Combine(fixture.SteamRoot, "userdata", "222", "730", "local", "cfg", "cs2_video.txt"), video);
            File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddDays(-3));
            File.SetLastWriteTimeUtc(newer, DateTime.UtcNow.AddMinutes(-5));

            var cs2 = GameFixture.Game("CS2");
            var state = fixture.Settings().Read(cs2, GameProfile.Performance);
            Expect.Equal(newer, state.FilePath, "arquivo escolhido");
            Expect.Equal(4, state.PendingChanges, "linhas que mudam");

            Expect.True(fixture.Settings().Apply(cs2, GameProfile.Performance, gameIsRunning: false).Success, "aplicar");
            var expected = video
                .Replace("\"setting.mat_vsync\"\t\t\"1\"", "\"setting.mat_vsync\"\t\t\"0\"")
                .Replace("\"setting.videocfg_shadow_quality\"\t\t\"2\"", "\"setting.videocfg_shadow_quality\"\t\t\"0\"")
                .Replace("\"setting.videocfg_particle_detail\"\t\t\"2\"", "\"setting.videocfg_particle_detail\"\t\t\"0\"")
                .Replace("\"setting.shaderquality\"\t\t\"1\"", "\"setting.shaderquality\"\t\t\"0\"");
            Expect.Equal(expected, File.ReadAllText(newer), "arquivo da conta mais recente");
            Expect.Equal(video, File.ReadAllText(older), "arquivo da outra conta");
        });

        run.Check("Minecraft: options.txt com nomes para os valores", () =>
        {
            using var fixture = new GameFixture();
            const string options = "version:3465\nenableVsync:true\nentityShadows:true\nparticles:0\nlang:pt_br\n";
            var file = GameFixture.Write(Path.Combine(fixture.Folders.RoamingAppData, ".minecraft", "options.txt"), options);
            var minecraft = GameFixture.Game("Minecraft");

            Expect.Lines(fixture.Settings().Read(minecraft, GameProfile.Performance).Rows.Select(row => $"{row.Label}: {row.Current} > {row.Target}").ToList(),
                "Sincronização vertical: Ligada > Desligada",
                "Sombras das entidades: Ligadas > Desligadas",
                "Partículas: Todas (0) > Mínimas (2)");
            Expect.True(fixture.Settings().Apply(minecraft, GameProfile.Performance, gameIsRunning: false).Success, "aplicar");
            Expect.Equal("version:3465\nenableVsync:false\nentityShadows:false\nparticles:2\nlang:pt_br\n", File.ReadAllText(file), "arquivo");
        });

        run.Check("Apex Legends: um perfil sem alvo para a linha a deixa como está", () =>
        {
            using var fixture = new GameFixture();
            const string video = "\"VideoConfig\"\n{\n\t\"setting.mat_vsync_mode\"\t\t\"1\"\n}\n";
            var file = GameFixture.Write(Path.Combine(fixture.Folders.SavedGames, "Respawn", "Apex", "local", "videoconfig.txt"), video);
            var apex = GameFixture.Game("Apex");

            var quality = fixture.Settings().Read(apex, GameProfile.Quality).Rows.Single();
            Expect.True(quality is { Current: "1", Target: "1", Changes: false }, $"linha no perfil Qualidade: {quality}");
            var performance = fixture.Settings().Read(apex, GameProfile.Performance).Rows.Single();
            Expect.True(performance is { Current: "1", Target: "Desligada (0)", Changes: true }, $"linha no perfil Desempenho: {performance}");

            var kept = fixture.Settings().Apply(apex, GameProfile.Quality, gameIsRunning: false);
            Expect.True(kept.Success && kept.Message.Contains("Nada foi alterado", StringComparison.Ordinal), kept.Message);
            Expect.Equal(video, File.ReadAllText(file), "arquivo");
        });

        run.Check("Ficam no máximo cinco cópias por arquivo", () =>
        {
            using var fixture = new GameFixture();
            var file = GameFixture.Write(fixture.FortniteConfig, FortniteOriginal);
            for (var round = 0; round < 7; round++)
            {
                var profile = round % 2 == 0 ? GameProfile.Performance : GameProfile.Quality;
                Expect.True(fixture.Settings().Apply(fortnite, profile, gameIsRunning: false).Success, $"aplicação {round + 1}");
                Thread.Sleep(30);
            }

            Expect.Equal(5, GameFixture.Backups(file).Count, "cópias");
            Expect.Equal(5, Directory.GetFiles(Path.GetDirectoryName(file)!, "*.sha256").Length, "somas de verificação");
        });
    }
}
