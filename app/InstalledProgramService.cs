using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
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
            var exitCode = process.ExitCode;
            // 3010 e 1641 são sucesso do Windows Installer: a remoção termina na reinicialização.
            if (exitCode is not (0 or 3010 or 1641))
            {
                Trace.WriteLine($"[dlrow] InstalledProgramService: desinstalador de {item.Name} terminou com o código {exitCode}.");
                return new WindowsAppActionResult(false, $"{item.Name}: o desinstalador não concluiu a remoção.");
            }

            // Um desinstalador que já tinha saído devolve o controle na mesma thread, que pode ser a
            // da janela. A releitura, a busca de pastas e a Lixeira rodam fora dela.
            return await Task.Run(() => FinishUninstallAsync(item, exitCode, cancellationToken)).ConfigureAwait(false);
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

    /// <summary>
    /// Depois de um desinstalador que terminou bem: confere que o programa saiu da lista do
    /// Windows, limpa as sobras e monta o resultado em frases.
    /// </summary>
    private static async Task<WindowsAppActionResult> FinishUninstallAsync(DebloatAppItem item, int exitCode, CancellationToken cancellationToken)
    {
        // Alguns desinstaladores se copiam para a pasta temporária e encerram na hora, com a
        // janela deles ainda aberta; outros terminam quando a pessoa cancela. Só um programa
        // que saiu da lista do Windows tem as sobras limpas.
        if (IsStillRegistered(item))
            return new WindowsAppActionResult(false, $"{item.Name}: o desinstalador terminou, mas o programa continua instalado. Nada foi apagado.");

        var residuals = await CleanupSafeResidualsAsync(item, cancellationToken).ConfigureAwait(false);
        var registryKeys = await RemoveMatchingAppRegistryRootsAsync(item, cancellationToken).ConfigureAwait(false);
        var sentences = new List<string> { $"{item.Name} foi desinstalado." };
        if (residuals.Recycled.Count > 0) sentences.Add($"Pastas enviadas para a Lixeira: {string.Join(", ", residuals.Recycled)}.");
        if (residuals.Removed.Count > 0) sentences.Add($"Pastas apagadas: {string.Join(", ", residuals.Removed)}.");
        if (residuals.Kept.Count > 0) sentences.Add($"Pastas que continuam no lugar: {string.Join(", ", residuals.Kept)}.");
        if (registryKeys > 0)
        {
            sentences.Add(registryKeys == 1
                ? "1 chave do programa saiu do Registro, com uma cópia guardada."
                : $"{registryKeys} chaves do programa saíram do Registro, com uma cópia guardada.");
        }
        if (sentences.Count == 1) sentences.Add("Nenhuma sobra foi encontrada.");
        if (exitCode is 3010 or 1641) sentences.Add("Reinicie o computador para concluir.");
        return new WindowsAppActionResult(true, string.Join(" ", sentences));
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
                            Detail = string.IsNullOrWhiteSpace(version) ? publisher : $"{publisher}, {version}",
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

    /// <summary>
    /// Relê a entrada de desinstalação na mesma raiz e visão em que o programa foi listado.
    /// Sem como conferir, o programa conta como ainda instalado.
    /// </summary>
    private static bool IsStillRegistered(DebloatAppItem item)
    {
        if (string.IsNullOrWhiteSpace(item.UninstallRegistrySubKey)) return true;
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(item.UninstallRegistryHive, item.UninstallRegistryView);
            using var key = baseKey.OpenSubKey(item.UninstallRegistrySubKey);
            return key is not null;
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] InstalledProgramService: entrada de {item.Name} não relida: {exception.Message}");
            return true;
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

    /// <summary>Apaga as chaves Software\&lt;nome do programa&gt;, cada uma com um backup .reg antes. Devolve quantas saíram.</summary>
    private static async Task<int> RemoveMatchingAppRegistryRootsAsync(DebloatAppItem item, CancellationToken cancellationToken)
    {
        var identity = new string(item.Name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        if (identity.Length < 5) return 0;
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
        return removed;
    }

    /// <summary>Pastas que foram para a Lixeira, que foram apagadas e que ficaram onde estavam.</summary>
    private sealed record ResidualCleanupResult(IReadOnlyList<string> Recycled, IReadOnlyList<string> Removed, IReadOnlyList<string> Kept);

    /// <summary>
    /// Procura pastas com o nome exato do programa. As da conta da pessoa (AppData, temporários)
    /// vão para a Lixeira, de onde podem voltar; as de Arquivos de Programas e ProgramData são
    /// apagadas por um processo elevado.
    /// </summary>
    private static async Task<ResidualCleanupResult> CleanupSafeResidualsAsync(DebloatAppItem item, CancellationToken cancellationToken)
    {
        var identity = new string(item.Name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        if (identity.Length < 5) return new ResidualCleanupResult(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());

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
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var recycled = new List<string>();
        var removed = new List<string>();
        var kept = new List<string>();
        var elevated = new List<string>();
        foreach (var candidate in safeCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsUnderMachineRoot(candidate)) elevated.Add(candidate);
            else if (MoveToRecycleBin(candidate)) recycled.Add(candidate);
            else kept.Add(candidate);
        }

        if (elevated.Count > 0)
        {
            var elevatedResult = await RemoveDirectoriesElevatedAsync(elevated, cancellationToken).ConfigureAwait(false);
            if (!elevatedResult.Success)
                Trace.WriteLine($"[dlrow] InstalledProgramService: limpeza elevada incompleta: {elevatedResult.Message}");
            // Vale o disco, não o código de saída: a limpeza elevada pode ter apagado só parte da lista.
            foreach (var directory in elevated) (Directory.Exists(directory) ? kept : removed).Add(directory);
        }
        return new ResidualCleanupResult(recycled, removed, kept);
    }

    /// <summary>
    /// Manda a pasta para a Lixeira da pessoa. Se ela não couber na Lixeira, o Windows pergunta
    /// antes de apagar de vez. Verdadeiro só quando a pasta saiu do lugar.
    /// </summary>
    private static bool MoveToRecycleBin(string directory)
    {
        try
        {
            var operation = new ShellFileOperation
            {
                Function = FoDelete,
                // A lista de caminhos termina com dois nulos; o segundo vem do marshaling.
                From = directory + '\0',
                Flags = FofSilent | FofNoConfirmation | FofAllowUndo | FofNoErrorUi | FofWantNukeWarning
            };
            var code = SHFileOperation(ref operation);
            if (code == 0 && !Directory.Exists(directory)) return true;
            Trace.WriteLine($"[dlrow] InstalledProgramService: pasta mantida ({directory}): a Lixeira devolveu {code}.");
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] InstalledProgramService: pasta mantida ({directory}): {exception.Message}");
        }
        return false;
    }

    private const uint FoDelete = 0x0003;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;
    private const ushort FofWantNukeWarning = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileOperation
    {
        public IntPtr Window;
        public uint Function;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool AnyOperationsAborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShellFileOperation operation);

    /// <summary>As pastas que valem para todos os usuários: as duas Arquivos de Programas e ProgramData.</summary>
    private static IReadOnlyList<string> MachineRoots() => new[]
        {
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData
        }
        .Select(Environment.GetFolderPath)
        .Where(path => !string.IsNullOrWhiteSpace(path))
        .Select(path => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>Verdadeiro para uma pasta dentro de uma das <see cref="MachineRoots"/>, nunca a própria raiz.</summary>
    private static bool IsUnderMachineRoot(string path) =>
        MachineRoots().Any(root => path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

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
            var exitCode = 0;
            foreach (var directory in directories)
            {
                // Uma pasta recusada ou presa não impede as outras; quem pediu confere no disco o que saiu.
                var fullPath = Path.GetFullPath(directory);
                if (!IsSafeElevatedCleanupPath(fullPath))
                {
                    exitCode = 2;
                    continue;
                }
                try
                {
                    if (Directory.Exists(fullPath)) Directory.Delete(fullPath, recursive: true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Trace.WriteLine($"[dlrow] limpeza interna elevada não apagou {fullPath}: {exception.Message}");
                    exitCode = 1;
                }
            }
            return exitCode;
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] limpeza interna elevada falhou: {exception.Message}");
            return 1;
        }
        finally { try { File.Delete(file); } catch { } }
    }

    /// <summary>
    /// A regra do processo elevado, que só recebe a lista: uma pasta dentro de Arquivos de Programas
    /// (os dois) ou ProgramData, nunca a raiz delas nem uma pasta do sistema.
    /// </summary>
    private static bool IsSafeElevatedCleanupPath(string path)
    {
        var normalized = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (normalized.Contains("..", StringComparison.Ordinal)) return false;
        return IsUnderMachineRoot(normalized) && !IsProtectedDirectory(new DirectoryInfo(normalized));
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
        // Só o nome exato: "discordptb" não é sobra do "Discord".
        return normalized.Length >= 5 && normalized.Equals(identity, StringComparison.OrdinalIgnoreCase);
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

    /// <summary>
    /// Separa o executável dos argumentos. Sem aspas, o Windows aceita caminhos com espaços
    /// ("C:\Program Files\App\uninstall.exe /S"): vale o primeiro espaço antes do qual há um
    /// arquivo, com ou sem ".exe". Sem nenhum, o corte é no primeiro espaço, como em "MsiExec.exe /X{...}".
    /// </summary>
    public static bool TrySplitCommand(string command, out string fileName, out string arguments)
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

        var separators = new[] { ' ', '\t' };
        for (var index = text.IndexOfAny(separators); index > 0; index = text.IndexOfAny(separators, index + 1))
        {
            var candidate = text[..index];
            var existing = File.Exists(candidate) ? candidate : File.Exists(candidate + ".exe") ? candidate + ".exe" : null;
            if (existing is null) continue;
            fileName = existing;
            arguments = text[index..].Trim();
            return true;
        }

        var separator = text.IndexOfAny(separators);
        if (separator < 0 || File.Exists(text))
        {
            fileName = text;
            return true;
        }

        fileName = text[..separator];
        arguments = text[separator..].Trim();
        return true;
    }
}
