using DlrowOptimizer;

/// <summary>Como o comando de desinstalação registrado vira executável e argumentos.</summary>
internal static class UninstallCommandTests
{
    public static void Run(TestRun run)
    {
        run.Check("Desinstalar: caminho com espaços e sem aspas", () => WithUninstaller(uninstaller =>
        {
            Expect.True(InstalledProgramService.TrySplitCommand($"{uninstaller} /S", out var fileName, out var arguments), "o comando não foi aceito");
            Expect.Equal(uninstaller, fileName, "executável");
            Expect.Equal("/S", arguments, "argumentos");
        }));

        run.Check("Desinstalar: caminho com espaços, sem aspas e sem .exe", () => WithUninstaller(uninstaller =>
        {
            Expect.True(InstalledProgramService.TrySplitCommand($"{uninstaller[..^".exe".Length]} /S", out var fileName, out var arguments), "o comando não foi aceito");
            Expect.Equal(uninstaller, fileName, "executável");
            Expect.Equal("/S", arguments, "argumentos");
        }));

        run.Check("Desinstalar: caminho com espaços, sem aspas e sem argumentos", () => WithUninstaller(uninstaller =>
        {
            Expect.True(InstalledProgramService.TrySplitCommand(uninstaller, out var fileName, out var arguments), "o comando não foi aceito");
            Expect.Equal(uninstaller, fileName, "executável");
            Expect.Equal(string.Empty, arguments, "argumentos");
        }));

        run.Check("Desinstalar: caminho entre aspas", () =>
        {
            Expect.True(InstalledProgramService.TrySplitCommand("\"C:\\Program Files\\Foo Bar\\uninstall.exe\" /S", out var fileName, out var arguments), "o comando não foi aceito");
            Expect.Equal("C:\\Program Files\\Foo Bar\\uninstall.exe", fileName, "executável");
            Expect.Equal("/S", arguments, "argumentos");
        });

        run.Check("Desinstalar: programa do sistema chamado pelo nome", () =>
        {
            Expect.True(InstalledProgramService.TrySplitCommand("MsiExec.exe /X{12345678-1234-1234-1234-123456789012}", out var fileName, out var arguments), "o comando não foi aceito");
            Expect.Equal("MsiExec.exe", fileName, "executável");
            Expect.Equal("/X{12345678-1234-1234-1234-123456789012}", arguments, "argumentos");
        });
    }

    /// <summary>Um desinstalador falso numa pasta com espaços no nome, apagado no fim.</summary>
    private static void WithUninstaller(Action<string> test)
    {
        var root = Path.Combine(Path.GetTempPath(), "Aetheris Uninstall Tests " + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "Foo Bar");
        Directory.CreateDirectory(folder);
        try
        {
            var uninstaller = Path.Combine(folder, "uninstall.exe");
            File.WriteAllBytes(uninstaller, []);
            test(uninstaller);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
