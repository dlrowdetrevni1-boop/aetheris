using System.Text;
using DlrowOptimizer;

/// <summary>
/// Pastas temporárias no lugar das do Windows, das lojas e dos jogos. Cada teste monta nelas os
/// arquivos de que precisa; tudo é apagado no fim.
/// </summary>
internal sealed class GameFixture : IDisposable
{
    public const string BackupMarker = ".dlrow-backup-";

    public GameFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "Aetheris-GameTests-" + Guid.NewGuid().ToString("N"));
        Folders = new GameEnvironment(Folder("local"), Folder("roaming"), Folder("programdata"), Folder("saved"), [Folder("steam")]);
    }

    public string Root { get; }

    public GameEnvironment Folders { get; }

    public string SteamRoot => Folders.SteamRoots[0];

    public string FortniteConfig =>
        Path.Combine(Folders.LocalAppData, "FortniteGame", "Saved", "Config", "WindowsClient", "GameUserSettings.ini");

    public GameSettingsService Settings() => new(() => Folders);

    public GameLibraryService Library(IReadOnlyList<StartMenuApp>? startMenu = null, bool protocols = true) =>
        new(() => Folders, () => new StartMenuRead(startMenu ?? [], Complete: true), _ => protocols);

    public static GameDefinition Game(string id) =>
        GameCatalog.Find(id) ?? throw new InvalidOperationException($"o catálogo não tem o jogo {id}");

    public string Folder(params string[] parts)
    {
        var path = Path.Combine([Root, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    public static string Write(string path, string text, Encoding? encoding = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    /// <summary>As cópias de segurança guardadas ao lado de um arquivo.</summary>
    public static IReadOnlyList<string> Backups(string file) =>
        Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + BackupMarker + "*")
            .Where(path => !path.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
            .ToList();

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"  aviso: a pasta temporária {Root} não foi apagada: {exception.Message}");
        }
    }
}
