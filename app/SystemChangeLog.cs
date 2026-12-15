using System.IO;
using System.Text;

namespace DlrowOptimizer;

/// <summary>Registro local, best-effort, das alterações feitas pelo aplicativo.</summary>
public static class SystemChangeLog
{
    private static readonly object Sync = new();

    private static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlrowOptimizer",
        "changes.log");

    public static void Record(string category, string detail)
    {
        try
        {
            lock (Sync)
            {
                var directory = Path.GetDirectoryName(LogPath)!;
                Directory.CreateDirectory(directory);
                var line = $"{DateTimeOffset.Now:O}\t{category}\t{detail}{Environment.NewLine}";
                File.AppendAllText(LogPath, line, Encoding.UTF8);
            }
        }
        catch
        {
            // O log nunca pode derrubar uma alteração que já foi aceita pelo Windows.
        }
    }

    public static string GetPath() => LogPath;

    public static IReadOnlyList<string> ReadRecent(int maxEntries = 100)
    {
        if (maxEntries <= 0) return Array.Empty<string>();
        try
        {
            if (!File.Exists(LogPath)) return Array.Empty<string>();
            return File.ReadLines(LogPath, Encoding.UTF8)
                .TakeLast(maxEntries)
                .ToArray();
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }
}
