using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>
/// Lê os programas registrados no Windows sem consultar Win32_Product, que pode
/// disparar reparos MSI. A remoção usa o desinstalador registrado pelo próprio programa.
/// </summary>
public sealed class InstalledProgramService
{
    private static readonly (RegistryHive Hive, RegistryView View, string Path, string Location)[] UninstallRoots =
    {
        (RegistryHive.CurrentUser, RegistryView.Default, @"Software\Microsoft\Windows\CurrentVersion\Uninstall", "HKCU"),
        (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "HKLM 64-bit"),
        (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "HKLM 32-bit")
    };

    public Task<IReadOnlyList<DebloatAppItem>> ReadAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Read(cancellationToken), cancellationToken);

    public async Task<WindowsAppActionResult> UninstallAsync(DebloatAppItem item, CancellationToken cancellationToken = default)
    {
        if (!item.CanUninstall || string.IsNullOrWhiteSpace(item.UninstallCommand))
            return new WindowsAppActionResult(false, $"{item.Name}: não possui um desinstalador registrado e seguro.");

        if (!TrySplitCommand(item.UninstallCommand, out var fileName, out var arguments))
            return new WindowsAppActionResult(false, $"{item.Name}: o comando de desinstalação não pôde ser interpretado.");

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Directory.Exists(item.InstallLocation) ? item.InstallLocation : AppContext.BaseDirectory
            };
            using var process = Process.Start(startInfo);
            if (process is null) return new WindowsAppActionResult(false, $"{item.Name}: o Windows não iniciou o desinstalador.");
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0)
                return new WindowsAppActionResult(false, $"{item.Name}: o desinstalador retornou código {process.ExitCode}.");

            var residuals = await CleanupSafeResidualsAsync(item, cancellationToken).ConfigureAwait(false);
            var registryResult = await RemoveExactUninstallEntryAsync(item, cancellationToken).ConfigureAwait(false);
            var appRegistryResult = await RemoveMatchingAppRegistryRootsAsync(item, cancellationToken).ConfigureAwait(false);
            var cleanup = new List<string>();
            if (residuals.Removed.Length > 0) cleanup.Add($"resíduos privados removidos: {residuals.Removed}");
            if (residuals.Failed.Length > 0) cleanup.Add($"resíduos preservados por permissão/UAC: {residuals.Failed}");
            if (registryResult.Length > 0) cleanup.Add(registryResult);
            if (appRegistryResult.Length > 0) cleanup.Add(appRegistryResult);
            return new WindowsAppActionResult(true, cleanup.Count == 0
                ? $"{item.Name} desinstalado pelo desinstalador registrado; nenhuma sobra privada segura foi encontrada."
                : $"{item.Name} desinstalado; {string.Join("; ", cleanup)}.");
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            return new WindowsAppActionResult(false, $"{item.Name}: a confirmação do UAC foi cancelada.");
        }
        catch (Exception exception)
        {
            return new WindowsAppActionResult(false, $"{item.Name}: falha na desinstalação. {exception.Message}");
        }
    }

    private static IReadOnlyList<DebloatAppItem> Read(CancellationToken cancellationToken)
    {
        var items = new List<DebloatAppItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in UninstallRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(root.Hive, root.View);
                using var uninstallKey = baseKey.OpenSubKey(root.Path);
                if (uninstallKey is null) continue;

                foreach (var subKeyName in uninstallKey.GetSubKeyNames())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        using var key = uninstallKey.OpenSubKey(subKeyName);
                        if (key is null) continue;
                        var displayName = key.GetValue("DisplayName")?.ToString()?.Trim();
                        if (string.IsNullOrWhiteSpace(displayName)) continue;
                        if (ConvertToInt(key.GetValue("SystemComponent")) == 1) continue;
                        if (string.Equals(key.GetValue("ReleaseType")?.ToString(), "Security Update", StringComparison.OrdinalIgnoreCase)) continue;

                        var uninstall = key.GetValue("QuietUninstallString")?.ToString()?.Trim();
                        if (string.IsNullOrWhiteSpace(uninstall)) uninstall = key.GetValue("UninstallString")?.ToString()?.Trim();
                        if (string.IsNullOrWhiteSpace(uninstall)) continue;

                        var publisher = key.GetValue("Publisher")?.ToString()?.Trim() ?? "Fabricante desconhecido";
                        var version = key.GetValue("DisplayVersion")?.ToString()?.Trim() ?? string.Empty;
                        var installLocation = key.GetValue("InstallLocation")?.ToString()?.Trim() ?? string.Empty;
                        var identity = $"{displayName}|{publisher}|{uninstall}";
                        if (!seen.Add(identity)) continue;

                        items.Add(new DebloatAppItem
                        {
                            Id = $"win32:{root.Location}:{subKeyName}",
                            Name = displayName,
                            Publisher = publisher,
                            Version = version,
                            InstallLocation = installLocation,
                            UninstallCommand = uninstall,
                            Detail = string.IsNullOrWhiteSpace(version) ? publisher : $"{publisher} · {version}",
                            Status = root.Location,
                            IsWindowsPackage = false,
                            CanUninstall = true,
                            UninstallRegistryHive = root.Hive,
                            UninstallRegistryView = root.View,
                            UninstallRegistrySubKey = $@"{root.Path}\{subKeyName}"
                        });
                    }
                    catch (Exception exception)
                    {
                        Trace.WriteLine($"[dlrow] InstalledProgramService: subchave {subKeyName} ignorada: {exception.Message}");
                    }
                }
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"[dlrow] InstalledProgramService: raiz {root.Location} indisponível: {exception.Message}");
            }
        }

        return items.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static async Task<string> RemoveExactUninstallEntryAsync(DebloatAppItem item, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(item.UninstallRegistrySubKey)) return string.Empty;
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(item.UninstallRegistryHive, item.UninstallRegistryView);
            using var key = baseKey.OpenSubKey(item.UninstallRegistrySubKey);
            if (key is null) return string.Empty;
            var displayName = key.GetValue("DisplayName")?.ToString()?.Trim();
            if (!string.Equals(displayName, item.Name, StringComparison.OrdinalIgnoreCase))
            {
                Trace.WriteLine($"[dlrow] InstalledProgramService: chave de desinstalação não corresponde a {item.Name}; remoção ignorada.");
                return "chave do Registro preservada porque não corresponde ao aplicativo selecionado";
            }

            var root = item.UninstallRegistryHive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";
            if (!await ExportRegistryKeyAsync($@"{root}\{item.UninstallRegistrySubKey}", item.UninstallRegistryHive, item.UninstallRegistryView, cancellationToken).ConfigureAwait(false))
                return "chave do Registro preservada porque o backup não pôde ser criado";
            var args = new List<string> { "delete", $@"{root}\{item.UninstallRegistrySubKey}", "/f" };
            if (item.UninstallRegistryHive == RegistryHive.LocalMachine)
                args.Add(item.UninstallRegistryView == RegistryView.Registry32 ? "/reg:32" : "/reg:64");
            var result = await ProcessRunner.RunCommandAsync("reg.exe", args, elevated: item.UninstallRegistryHive == RegistryHive.LocalMachine, timeoutMs: 15000, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!result.Success)
            {
                Trace.WriteLine($"[dlrow] InstalledProgramService: falha ao remover registro de {item.Name}: {result.Combined}");
                return "chave do Registro não removida: " + (string.IsNullOrWhiteSpace(result.FriendlyMessage) ? "permissão ou chave indisponível" : result.FriendlyMessage);
            }
            return "chave exata do Registro removida";
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] InstalledProgramService: falha ao limpar registro de {item.Name}: {exception}");
            return "chave do Registro preservada: " + exception.Message;
        }
    }

    private static readonly string RegistryBackupDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlrowOptimizer",
        "registry-backups");

    /// <summary>
    /// Exporta a chave para um arquivo .reg antes da remoção. Sem um backup
    /// gravado em disco a chave não é apagada; o arquivo pode ser reimportado
    /// com um duplo clique para desfazer.
    /// </summary>
    private static async Task<bool> ExportRegistryKeyAsync(string keyPath, RegistryHive hive, RegistryView view, CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(RegistryBackupDirectory);
            var file = Path.Combine(RegistryBackupDirectory, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.reg");
            var args = new List<string> { "export", keyPath, file, "/y" };
            if (hive == RegistryHive.LocalMachine) args.Add(view == RegistryView.Registry32 ? "/reg:32" : "/reg:64");
            var result = await ProcessRunner.RunCommandAsync("reg.exe", args, elevated: false, timeoutMs: 15000, cancellationToken: cancellationToken).ConfigureAwait(false);
            return result.Success && File.Exists(file) && new FileInfo(file).Length > 0;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Trace.WriteLine($"[dlrow] InstalledProgramService: backup do Registro falhou ({keyPath}): {exception.Message}");
            return false;
        }
    }

    private static async Task<string> RemoveMatchingAppRegistryRootsAsync(DebloatAppItem item, CancellationToken cancellationToken)
    {
        var identity = new string(item.Name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        if (identity.Length < 5) return string.Empty;
        var roots = new[]
        {
            (Hive: RegistryHive.CurrentUser, View: RegistryView.Default, Prefix: "HKCU"),
            (Hive: RegistryHive.LocalMachine, View: RegistryView.Registry64, Prefix: "HKLM"),
            (Hive: RegistryHive.LocalMachine, View: RegistryView.Registry32, Prefix: "HKLM")
        };
        var candidates = new List<(RegistryHive Hive, RegistryView View, string Name, string Prefix)>();
        foreach (var root in roots)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(root.Hive, root.View);
                using var software = baseKey.OpenSubKey("Software");
                if (software is null) continue;
                foreach (var name in software.GetSubKeyNames())
                {
                    var normalized = new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                    if (normalized.Equals(identity, StringComparison.OrdinalIgnoreCase)) candidates.Add((root.Hive, root.View, name, root.Prefix));
                }
            }
            catch (Exception exception) { Trace.WriteLine($"[dlrow] InstalledProgramService: varredura de registro ignorada: {exception.Message}"); }
        }

        var removed = 0;
        foreach (var candidate in candidates.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await ExportRegistryKeyAsync($@"{candidate.Prefix}\Software\{candidate.Name}", candidate.Hive, candidate.View, cancellationToken).ConfigureAwait(false))
            {
                Trace.WriteLine($"[dlrow] InstalledProgramService: chave de aplicativo preservada ({candidate.Name}): backup não criado.");
                continue;
            }
            var args = new List<string> { "delete", $@"{candidate.Prefix}\Software\{candidate.Name}", "/f" };
            if (candidate.Hive == RegistryHive.LocalMachine) args.Add(candidate.View == RegistryView.Registry32 ? "/reg:32" : "/reg:64");
            var result = await ProcessRunner.RunCommandAsync("reg.exe", args, elevated: candidate.Hive == RegistryHive.LocalMachine, timeoutMs: 15000, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (result.Success) removed++;
            else Trace.WriteLine($"[dlrow] InstalledProgramService: chave de aplicativo preservada ({candidate.Name}): {result.Combined}");
        }
        return removed == 0 ? string.Empty : $"{removed} chave(s) direta(s) do aplicativo removida(s) do Registro";
    }

    private sealed record ResidualCleanupResult(string Removed, string Failed);

    private static async Task<ResidualCleanupResult> CleanupSafeResidualsAsync(DebloatAppItem item, CancellationToken cancellationToken)
    {
        var identity = new string(item.Name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        if (identity.Length < 5) return new ResidualCleanupResult(string.Empty, string.Empty);

        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.GetTempPath()
        }
        .Where(path => !string.IsNullOrWhiteSpace(path))
        .Select(path => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(item.InstallLocation)) candidates.Add(item.InstallLocation.Trim().Trim('"'));
        foreach (var root in roots)
        {
            AddMatchingChildren(root, identity, candidates);
            AddMatchingChildren(Path.Combine(root, "Programs"), identity, candidates);
            AddMatchingChildren(Path.Combine(root, "Packages"), identity, candidates);
        }

        var safeCandidates = candidates
            .Select(Path.GetFullPath)
            .Where(path => IsUnderAllowedRoot(path, roots))
            .Where(path => !string.Equals(path, Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase))
            .Where(path => MatchesApplicationDirectory(new DirectoryInfo(path).Name, identity))
            .Where(path => !IsProtectedDirectory(new DirectoryInfo(path)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var removed = new List<string>();
        var elevated = new List<string>();
        foreach (var candidate in safeCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsMachineRoot(candidate, roots)) elevated.Add(candidate);
            else
            {
                try
                {
                    if (Directory.Exists(candidate))
                    {
                        Directory.Delete(candidate, recursive: true);
                        removed.Add(candidate);
                    }
                }
                catch (Exception exception) { Trace.WriteLine($"[dlrow] InstalledProgramService: resíduo privado preservado ({candidate}): {exception.Message}"); }
            }
        }

        if (elevated.Count > 0)
        {
            var elevatedResult = await RemoveDirectoriesElevatedAsync(elevated, cancellationToken).ConfigureAwait(false);
            if (elevatedResult.Success) removed.AddRange(elevated);
            else return new ResidualCleanupResult(string.Join(", ", removed.Distinct(StringComparer.OrdinalIgnoreCase)), string.Join(", ", elevated));
        }
        return new ResidualCleanupResult(string.Join(", ", removed.Distinct(StringComparer.OrdinalIgnoreCase)), string.Empty);
    }

    private static bool IsMachineRoot(string path, IReadOnlyCollection<string> roots) =>
        roots.Where(root => root.Contains("Program Files", StringComparison.OrdinalIgnoreCase) || root.Contains("ProgramData", StringComparison.OrdinalIgnoreCase))
            .Any(root => path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    private static async Task<(bool Success, string Message)> RemoveDirectoriesElevatedAsync(IEnumerable<string> directories, CancellationToken cancellationToken)
    {
        var file = Path.Combine(Path.GetTempPath(), "dlrow-cleanup-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(directories.ToArray()), cancellationToken).ConfigureAwait(false);
            var startInfo = new ProcessStartInfo
            {
                FileName = Environment.ProcessPath ?? throw new InvalidOperationException("Executável do aplicativo não localizado."),
                Arguments = $"--dlrow-cleanup \"{file}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true
            };
            using var process = Process.Start(startInfo);
            if (process is null) return (false, "Limpeza elevada não foi iniciada");
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode == 0 ? (true, string.Empty) : (false, $"A limpeza elevada retornou código {process.ExitCode}");
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223) { return (false, "UAC cancelado"); }
        catch (Exception exception) { Trace.WriteLine($"[dlrow] InstalledProgramService: limpeza elevada falhou: {exception}"); return (false, exception.Message); }
        finally { try { File.Delete(file); } catch { } }
    }

    public static int RunElevatedCleanup(string file)
    {
        try
        {
            var directories = JsonSerializer.Deserialize<string[]>(File.ReadAllText(file)) ?? Array.Empty<string>();
            foreach (var directory in directories)
            {
                var fullPath = Path.GetFullPath(directory);
                if (!IsSafeElevatedCleanupPath(fullPath)) return 2;
                if (Directory.Exists(fullPath)) Directory.Delete(fullPath, recursive: true);
            }
            return 0;
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] limpeza interna elevada falhou: {exception.Message}");
            return 1;
        }
        finally { try { File.Delete(file); } catch { } }
    }

    private static bool IsSafeElevatedCleanupPath(string path)
    {
        var normalized = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(normalized, Path.GetPathRoot(normalized)?.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return false;
        if (normalized.Contains("..", StringComparison.Ordinal)) return false;
        return normalized.Contains("\\Program Files\\", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("\\ProgramData\\", StringComparison.OrdinalIgnoreCase);
    }

    private static void AddMatchingChildren(string root, string identity, ISet<string> candidates)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (var path in Directory.EnumerateDirectories(root, "*", SearchOption.TopDirectoryOnly))
            {
                var leaf = Path.GetFileName(path);
                if (MatchesApplicationDirectory(leaf, identity)) candidates.Add(path);
            }
        }
        catch (Exception exception) { Trace.WriteLine($"[dlrow] InstalledProgramService: diretório de resíduos ignorado ({root}): {exception.Message}"); }
    }

    private static bool IsUnderAllowedRoot(string fullPath, IReadOnlyCollection<string> roots) =>
        roots.Any(root => fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    private static bool MatchesApplicationDirectory(string? leaf, string identity)
    {
        var normalized = new string((leaf ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return normalized.Length >= 5 && (normalized.Equals(identity, StringComparison.OrdinalIgnoreCase) || normalized.StartsWith(identity, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsProtectedDirectory(DirectoryInfo directory)
    {
        var leaf = directory.Name.Trim();
        return leaf.Equals("Windows", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("System32", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("Common Files", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("Common Files (x86)", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("Microsoft Shared", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("Drivers", StringComparison.OrdinalIgnoreCase);
    }

    private static int? ConvertToInt(object? value) => value switch
    {
        int number => number,
        uint number => unchecked((int)number),
        string text when int.TryParse(text, out var parsed) => parsed,
        _ => null
    };

    private static bool TrySplitCommand(string command, out string fileName, out string arguments)
    {
        fileName = string.Empty;
        arguments = string.Empty;
        var text = command.Trim();
        if (text.Length == 0) return false;

        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            if (end <= 1) return false;
            fileName = text[1..end];
            arguments = text[(end + 1)..].Trim();
            return true;
        }

        var separator = text.IndexOfAny(new[] { ' ', '\t' });
        if (separator < 0)
        {
            fileName = text;
            return true;
        }

        fileName = text[..separator];
        arguments = text[separator..].Trim();
        return true;
    }
}
