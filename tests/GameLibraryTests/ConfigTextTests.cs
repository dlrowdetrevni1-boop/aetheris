using DlrowOptimizer;

/// <summary>A leitura e a troca de valores no texto dos arquivos de configuração.</summary>
internal static class ConfigTextTests
{
    public static void Run(TestRun run)
    {
        run.Check("INI: troca só o valor pedido e o resto fica igual, caractere por caractere", () =>
        {
            const string original = "[ScalabilityGroups]\r\nsg.ResolutionQuality=100.000000\r\nsg.ShadowQuality=2\r\n\r\n[/Script/Engine.GameUserSettings]\r\nbUseVSync=True\r\n";
            var changed = GameConfigText.Write(GameConfigFormat.Ini, original, "sg.ShadowQuality", _ => "0");
            Expect.Equal(original.Replace("sg.ShadowQuality=2", "sg.ShadowQuality=0"), changed, "texto");
        });

        run.Check("INI: a chave vale sem diferenciar maiúsculas e os espaços em volta ficam", () =>
        {
            const string original = "  busevsync = True  \nOther=1\n";
            Expect.Equal("True", GameConfigText.Read(GameConfigFormat.Ini, original, "bUseVSync"), "valor lido");
            var changed = GameConfigText.Write(GameConfigFormat.Ini, original, "bUseVSync", _ => "False");
            Expect.Equal("  busevsync = False  \nOther=1\n", changed, "texto");
        });

        run.Check("INI: uma chave que é o começo ou o fim de outra não é confundida", () =>
        {
            const string original = "sg.ShadowQualityExtra=5\nmy.sg.ShadowQuality=7\nsg.ShadowQuality=3\n";
            Expect.Equal("3", GameConfigText.Read(GameConfigFormat.Ini, original, "sg.ShadowQuality"), "valor lido");
            var changed = GameConfigText.Write(GameConfigFormat.Ini, original, "sg.ShadowQuality", _ => "0");
            Expect.Equal("sg.ShadowQualityExtra=5\nmy.sg.ShadowQuality=7\nsg.ShadowQuality=0\n", changed, "texto");
        });

        run.Check("INI: a mesma chave em duas seções é trocada nas duas", () =>
        {
            const string original = "[A]\nbUseVSync=True\n[B]\nbUseVSync=True\n";
            var changed = GameConfigText.Write(GameConfigFormat.Ini, original, "bUseVSync", _ => "False");
            Expect.Equal("[A]\nbUseVSync=False\n[B]\nbUseVSync=False\n", changed, "texto");
        });

        run.Check("Uma chave que não está no arquivo não é acrescentada", () =>
        {
            const string original = "[A]\nOther=1\n";
            Expect.True(GameConfigText.Read(GameConfigFormat.Ini, original, "bUseVSync") is null, "a chave ausente foi lida");
            Expect.Equal(original, GameConfigText.Write(GameConfigFormat.Ini, original, "bUseVSync", _ => "False"), "texto");
        });

        run.Check("Devolver nulo deixa a linha como está", () =>
        {
            const string original = "bUseVSync=Talvez\n";
            Expect.Equal(original, GameConfigText.Write(GameConfigFormat.Ini, original, "bUseVSync", _ => null), "texto");
        });

        run.Check("KeyValues: troca o valor entre aspas e mantém tabulação e comentário", () =>
        {
            const string original = "\"VideoConfig\"\n{\n\t\"setting.mat_vsync\"\t\t\"1\"\t// vsync\n\t\"setting.shaderquality\"\t\t\"1\"\n}\n";
            Expect.Equal("1", GameConfigText.Read(GameConfigFormat.KeyValues, original, "setting.mat_vsync"), "valor lido");
            var changed = GameConfigText.Write(GameConfigFormat.KeyValues, original, "setting.mat_vsync", _ => "0");
            Expect.Equal(original.Replace("\"setting.mat_vsync\"\t\t\"1\"", "\"setting.mat_vsync\"\t\t\"0\""), changed, "texto");
        });

        run.Check("KeyValues: uma chave que é o começo de outra não é confundida", () =>
        {
            const string original = "\t\"setting.mat_vsync_mode\"\t\"2\"\n\t\"setting.mat_vsync\"\t\"1\"\n";
            Expect.Equal("1", GameConfigText.Read(GameConfigFormat.KeyValues, original, "setting.mat_vsync"), "valor lido");
        });

        run.Check("Options: a chave diferencia maiúsculas e não casa com o começo de outra", () =>
        {
            const string original = "enableVsyncExtra:false\nenableVsync:true\nparticles:0\n";
            Expect.Equal("true", GameConfigText.Read(GameConfigFormat.Options, original, "enableVsync"), "valor lido");
            Expect.True(GameConfigText.Read(GameConfigFormat.Options, original, "enablevsync") is null, "a chave em minúsculas foi aceita");
            var changed = GameConfigText.Write(GameConfigFormat.Options, original, "particles", _ => "2");
            Expect.Equal("enableVsyncExtra:false\nenableVsync:true\nparticles:2\n", changed, "texto");
        });

        run.Check("A quebra de linha do arquivo fica como estava", () =>
        {
            const string original = "enableVsync:true\r\nparticles:0\r\n";
            var changed = GameConfigText.Write(GameConfigFormat.Options, original, "enableVsync", _ => "false");
            Expect.Equal("enableVsync:false\r\nparticles:0\r\n", changed, "texto");
        });

        run.Check("A última linha sem quebra no fim também é trocada", () =>
        {
            var changed = GameConfigText.Write(GameConfigFormat.Ini, "A=1\nbUseVSync=True", "bUseVSync", _ => "False");
            Expect.Equal("A=1\nbUseVSync=False", changed, "texto");
        });

        run.Check("Liga/desliga: lê e escreve do jeito que o arquivo escreve", () =>
        {
            Expect.Equal<bool?>(true, GameConfigValue.ReadToggle("True"), "True");
            Expect.Equal<bool?>(false, GameConfigValue.ReadToggle("0"), "0");
            Expect.Equal<bool?>(true, GameConfigValue.ReadToggle(" true "), "true com espaços");
            Expect.Equal<bool?>(null, GameConfigValue.ReadToggle("on"), "on");
            Expect.Equal("False", GameConfigValue.FormatToggle("True", false), "como True");
            Expect.Equal("false", GameConfigValue.FormatToggle("true", false), "como true");
            Expect.Equal("FALSE", GameConfigValue.FormatToggle("TRUE", false), "como TRUE");
            Expect.Equal("0", GameConfigValue.FormatToggle("1", false), "como 1");
            Expect.Equal("1", GameConfigValue.FormatToggle("0", true), "como 0");
        });

        run.Check("Nível: aceita casas decimais zeradas e escreve com as mesmas casas", () =>
        {
            Expect.True(GameConfigValue.TryReadLevel("3", out var whole) && whole == 3, "3");
            Expect.True(GameConfigValue.TryReadLevel("3.000000", out var padded) && padded == 3, "3.000000");
            Expect.True(!GameConfigValue.TryReadLevel("2.5", out _), "2.5 foi aceito");
            Expect.True(!GameConfigValue.TryReadLevel("Ultra", out _), "Ultra foi aceito");
            Expect.True(!GameConfigValue.TryReadLevel("", out _), "vazio foi aceito");
            Expect.Equal("0.000000", GameConfigValue.FormatLevel("3.000000", 0), "seis casas");
            Expect.Equal("1", GameConfigValue.FormatLevel("3", 1), "sem casas");
        });
    }
}
