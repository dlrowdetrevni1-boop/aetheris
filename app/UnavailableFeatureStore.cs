using System.IO;
using System.Text.Json;

namespace DlrowOptimizer;

/// <summary>Persiste apenas identificadores de recursos que falharam de forma confirmada.</summary>
internal static class UnavailableFeatureStore
{
    private static readonly string Path = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Aetheris",
        "unavailable-features.json");

    public static async Task<HashSet<string>> LoadAsync()
    {
        try
        {
            if (!File.Exists(Path)) return new(StringComparer.OrdinalIgnoreCase);
            var json = await File.ReadAllTextAsync(Path).ConfigureAwait(false);
            var values = JsonSerializer.Deserialize<string[]>(json) ?? Array.Empty<string>();
            return values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch { return new(StringComparer.OrdinalIgnoreCase); }
    }

    public static async Task SaveAsync(IEnumerable<string> values)
    {
        try
        {
            var folder = System.IO.Path.GetDirectoryName(Path)!;
            Directory.CreateDirectory(folder);
            var temporary = Path + ".tmp-" + Guid.NewGuid().ToString("N");
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(values.Distinct(StringComparer.OrdinalIgnoreCase).Order())).ConfigureAwait(false);
            File.Move(temporary, Path, overwrite: true);
        }
        catch { }
    }
}
