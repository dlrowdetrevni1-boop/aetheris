using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>
/// As pastas onde lojas e jogos guardam o que o Aetheris lê. Existe como valor para os testes
/// poderem apontar tudo para uma pasta temporária.
/// </summary>
public sealed record GameEnvironment(
    string LocalAppData,
    string RoamingAppData,
    string ProgramData,
    string SavedGames,
    IReadOnlyList<string> SteamRoots)
{
    private static readonly Guid SavedGamesFolder = new("4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4");

    public static GameEnvironment Current()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new GameEnvironment(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            KnownFolder(SavedGamesFolder) ?? Path.Combine(profile, "Saved Games"),
            SteamLibrary.FindRoots());
    }

    // "Jogos Salvos" pode ter sido movida para outra unidade; o Windows é quem sabe onde ela está.
    private static string? KnownFolder(Guid folder)
    {
        var pointer = IntPtr.Zero;
        try
        {
            return SHGetKnownFolderPath(folder, 0, IntPtr.Zero, out pointer) == 0 ? Marshal.PtrToStringUni(pointer) : null;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
        finally
        {
            if (pointer != IntPtr.Zero) Marshal.FreeCoTaskMem(pointer);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
}

/// <summary>Lê as bibliotecas da Steam: onde cada jogo está instalado e os arquivos por conta.</summary>
public static class SteamLibrary
{
    private static readonly Regex LibraryPath = new(@"""path""\s*""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex InstallDir = new(@"""installdir""\s*""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>As pastas onde a Steam está instalada, pelo Registro e pelo caminho padrão.</summary>
    public static IReadOnlyList<string> FindRoots()
    {
        var roots = new List<string>();

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var normalized = path.Replace('/', '\\').TrimEnd('\\');
            if (Directory.Exists(normalized) && !roots.Contains(normalized, StringComparer.OrdinalIgnoreCase)) roots.Add(normalized);
        }

        Add(ReadRegistry(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"));
        Add(ReadRegistry(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"));
        Add(ReadRegistry(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"));
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(programFiles)) Add(Path.Combine(programFiles, "Steam"));
        return roots;
    }

    /// <summary>A pasta do jogo, quando uma biblioteca tem o manifesto dele e a pasta existe.</summary>
    public static string? FindInstallDir(IEnumerable<string> roots, int appId)
    {
        foreach (var library in Libraries(roots))
        {
            try
            {
                var manifest = Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf");
                if (!File.Exists(manifest)) continue;
                var match = InstallDir.Match(File.ReadAllText(manifest));
                if (!match.Success) continue;
                var folder = Path.Combine(library, "steamapps", "common", Unescape(match.Groups[1].Value));
                if (Directory.Exists(folder)) return folder;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Uma biblioteca ilegível não impede a leitura das outras.
            }
        }

        return null;
    }

    /// <summary>
    /// Um arquivo que a Steam guarda por conta, em <c>userdata\&lt;conta&gt;\&lt;jogo&gt;</c>. Devolve o
    /// de cada conta que jogou neste PC.
    /// </summary>
    public static IEnumerable<string> FindUserFiles(IEnumerable<string> roots, int appId, string relativePath)
    {
        var found = new List<string>();
        foreach (var root in roots)
        {
            try
            {
                var userData = Path.Combine(root, "userdata");
                if (!Directory.Exists(userData)) continue;
                foreach (var account in Directory.EnumerateDirectories(userData))
                {
                    var file = Path.Combine(account, appId.ToString(System.Globalization.CultureInfo.InvariantCulture), relativePath);
                    if (File.Exists(file)) found.Add(file);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return found;
    }

    /// <summary>Cada instalação da Steam e as bibliotecas extras que ela lista em libraryfolders.vdf.</summary>
    private static List<string> Libraries(IEnumerable<string> roots)
    {
        var libraries = new List<string>();
        foreach (var root in roots)
        {
            AddDistinct(libraries, root);
            try
            {
                var index = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(index)) continue;
                foreach (Match match in LibraryPath.Matches(File.ReadAllText(index)))
                {
                    var path = Unescape(match.Groups[1].Value).TrimEnd('\\');
                    if (Directory.Exists(path)) AddDistinct(libraries, path);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return libraries;
    }

    private static void AddDistinct(List<string> list, string path)
    {
        if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
    }

    // Os arquivos da Steam escrevem a barra invertida dobrada.
    private static string Unescape(string value) => value.Replace(@"\\", @"\");

    private static string? ReadRegistry(RegistryKey hive, string path, string name)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            return key?.GetValue(name) as string;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}

/// <summary>Um jogo no registro de instalações do Epic Games Launcher.</summary>
public sealed record EpicInstall(string AppName, string InstallLocation, string? CatalogNamespace, string? CatalogItemId)
{
    /// <summary>O endereço que o próprio launcher usa nos atalhos que cria.</summary>
    public string LaunchUri => string.IsNullOrWhiteSpace(CatalogNamespace) || string.IsNullOrWhiteSpace(CatalogItemId)
        ? $"com.epicgames.launcher://apps/{Uri.EscapeDataString(AppName)}?action=launch&silent=true"
        : $"com.epicgames.launcher://apps/{Uri.EscapeDataString(CatalogNamespace)}%3A{Uri.EscapeDataString(CatalogItemId)}%3A{Uri.EscapeDataString(AppName)}?action=launch&silent=true";
}

/// <summary>Lê os manifestos <c>.item</c> que o Epic Games Launcher grava para cada jogo instalado.</summary>
public static class EpicLibrary
{
    public static EpicInstall? Find(string programData, string appName)
    {
        var manifests = Path.Combine(programData, "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(manifests)) return null;

        try
        {
            foreach (var manifest in Directory.EnumerateFiles(manifests, "*.item", SearchOption.TopDirectoryOnly))
            {
                if (Read(manifest) is { } install &&
                    install.AppName.Equals(appName, StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(install.InstallLocation))
                {
                    return install;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static EpicInstall? Read(string manifest)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifest));
            var root = document.RootElement;
            var appName = Text(root, "AppName");
            var location = Text(root, "InstallLocation");
            if (string.IsNullOrWhiteSpace(appName) || string.IsNullOrWhiteSpace(location)) return null;
            return new EpicInstall(appName, location, Text(root, "CatalogNamespace"), Text(root, "CatalogItemId"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>Um produto da Riot instalado. A pasta é nula quando os metadados não a informam.</summary>
public sealed record RiotProduct(string Product, string? InstallLocation);

/// <summary>Lê o que o Riot Client grava em ProgramData: onde ele está e quais jogos instalou.</summary>
public static class RiotInstalls
{
    private static readonly Regex InstallPath = new(@"^\s*product_install_full_path:\s*""?(?<path>[^""\r\n]+?)""?\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>O RiotClientServices.exe registrado em RiotClientInstalls.json, se ainda existe.</summary>
    public static string? FindClient(string programData)
    {
        try
        {
            var index = Path.Combine(programData, "Riot Games", "RiotClientInstalls.json");
            if (!File.Exists(index)) return null;
            using var document = JsonDocument.Parse(File.ReadAllText(index));
            foreach (var name in new[] { "rc_default", "rc_live", "rc_beta" })
            {
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty(name, out var value) &&
                    value.ValueKind == JsonValueKind.String &&
                    value.GetString() is { Length: > 0 } path)
                {
                    var normalized = path.Replace('/', '\\');
                    if (File.Exists(normalized)) return normalized;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        return null;
    }

    /// <summary>
    /// O produto (por exemplo <c>valorant</c>) na linha de atualização live. Os metadados que
    /// apontam para uma pasta que não existe mais são sobra de uma desinstalação.
    /// </summary>
    public static RiotProduct? FindProduct(string programData, string product)
    {
        try
        {
            var id = product + ".live";
            var metadata = Path.Combine(programData, "Riot Games", "Metadata", id);
            if (!Directory.Exists(metadata)) return null;

            var settings = Path.Combine(metadata, id + ".product_settings.yaml");
            if (!File.Exists(settings)) return new RiotProduct(product, null);

            var match = InstallPath.Match(File.ReadAllText(settings));
            if (!match.Success) return new RiotProduct(product, null);

            var folder = match.Groups["path"].Value.Replace('/', '\\').TrimEnd('\\');
            return Directory.Exists(folder) ? new RiotProduct(product, folder) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Um item do menu Iniciar. <see cref="AppId"/> é o que <c>shell:AppsFolder</c> abre.</summary>
public sealed record StartMenuApp(string Name, string AppId);

/// <summary>Os itens lidos do menu Iniciar. <see cref="Complete"/> é falso quando a leitura falhou ou passou do tempo.</summary>
public sealed record StartMenuRead(IReadOnlyList<StartMenuApp> Apps, bool Complete);

/// <summary>
/// Lista o menu Iniciar pela pasta de aplicativos do shell, a mesma origem do Get-StartApps:
/// traz os atalhos de programas comuns e os aplicativos da Microsoft Store.
/// </summary>
public static class StartMenuApps
{
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(15);

    public static StartMenuRead ReadAll()
    {
        var apps = new List<StartMenuApp>();
        var finished = false;

        // Os objetos do shell pertencem a uma thread STA; a leitura roda numa thread só dela.
        var thread = new Thread(() =>
        {
            try
            {
                if (Type.GetTypeFromProgID("Shell.Application") is not { } type)
                {
                    AppLogger.Warning("O menu Iniciar não foi lido", "Shell.Application não está registrado");
                    return;
                }

                dynamic shell = Activator.CreateInstance(type)!;
                dynamic? folder = shell.NameSpace("shell:AppsFolder");
                if (folder is null)
                {
                    AppLogger.Warning("O menu Iniciar não foi lido", "a pasta shell:AppsFolder não abriu");
                    return;
                }

                foreach (dynamic item in folder.Items())
                {
                    string? name = item.Name;
                    string? id = item.Path;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) continue;
                    lock (apps) apps.Add(new StartMenuApp(name, id));
                }

                lock (apps) finished = true;
            }
            catch (Exception exception)
            {
                AppLogger.Warning("O menu Iniciar não foi lido", exception.Message);
            }
        })
        {
            IsBackground = true,
            Name = "Aetheris.StartMenu"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        if (!thread.Join(ReadLimit)) AppLogger.Warning("A leitura do menu Iniciar passou do tempo limite");
        lock (apps) return new StartMenuRead(apps.ToList(), finished);
    }
}
