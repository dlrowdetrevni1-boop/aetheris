using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace DlrowOptimizer;

public sealed record StartupActionResult(bool Success, string Message, string Detail = "");

/// <summary>
/// Gerencia somente entradas de inicialização que o Windows expõe no Registro e na
/// pasta Startup. A desativação move a entrada para um backup próprio, sem apagar o comando.
/// </summary>
public sealed class StartupService
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string DisabledRoot = @"Software\DlrowOptimizer\DisabledStartup";

    public Task<IReadOnlyList<StartupItem>> ReadAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Read(cancellationToken), cancellationToken);

    public Task<StartupActionResult> SetEnabledAsync(StartupItem item, bool enabled, CancellationToken cancellationToken = default) =>
        Task.Run(() => SetEnabled(item, enabled, cancellationToken), cancellationToken);

    private static IReadOnlyList<StartupItem> Read(CancellationToken cancellationToken)
    {
        var items = new List<StartupItem>();
        ReadRunKey(Registry.CurrentUser, "HKCU", requiresAdministrator: false, items, cancellationToken);
        ReadRunKey(Registry.LocalMachine, "HKLM", requiresAdministrator: true, items, cancellationToken);
        ReadStartupFolder(items, cancellationToken);
        ReadDisabledRunKeys(items, cancellationToken);
        ReadDisabledStartupFiles(items, cancellationToken);
        return items.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static void ReadRunKey(
        RegistryKey root,
        string hiveName,
        bool requiresAdministrator,
        List<StartupItem> items,
        CancellationToken cancellationToken)
    {
        try
        {
            using var key = root.OpenSubKey(RunPath);
            if (key is null) return;
            foreach (var name in key.GetValueNames())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var command = key.GetValue(name)?.ToString();
                if (string.IsNullOrWhiteSpace(command)) continue;
                items.Add(new StartupItem
                {
                    Id = $"run:{hiveName}:{name}",
                    Name = name,
                    Command = command,
                    Location = DescribeScope(hiveName),
                    Detail = command,
                    Status = "Ativo",
                    Enabled = true,
                    RequiresAdministrator = requiresAdministrator
                });
            }
        }
        catch (Exception exception) { Trace.WriteLine($"[dlrow] StartupService: leitura {hiveName} falhou: {exception.Message}"); }
    }

    private static void ReadDisabledRunKeys(List<StartupItem> items, CancellationToken cancellationToken)
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(DisabledRoot);
            if (root is null) return;
            foreach (var hiveName in new[] { "HKCU", "HKLM" })
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var key = root.OpenSubKey(hiveName);
                if (key is null) continue;
                foreach (var name in key.GetValueNames())
                {
                    var command = key.GetValue(name)?.ToString();
                    if (string.IsNullOrWhiteSpace(command)) continue;
                    items.Add(new StartupItem
                    {
                        Id = $"disabled:{hiveName}:{name}",
                        Name = name,
                        Command = command,
                        Location = DescribeScope(hiveName),
                        Detail = command,
                        Status = "Desativado",
                        Enabled = false,
                        RequiresAdministrator = hiveName == "HKLM"
                    });
                }
            }
        }
        catch (Exception exception) { Trace.WriteLine($"[dlrow] StartupService: backup de inicialização indisponível: {exception.Message}"); }
    }

    private static void ReadDisabledStartupFiles(List<StartupItem> items, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DlrowOptimizer", "DisabledStartupFiles");
        if (!Directory.Exists(folder)) return;
        try
        {
            foreach (var metadata in Directory.EnumerateFiles(folder, "*.source"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var backup = metadata[..^".source".Length];
                var original = File.ReadAllText(metadata);
                if (!File.Exists(backup) || string.IsNullOrWhiteSpace(original)) continue;
                items.Add(new StartupItem
                {
                    Id = $"folder-disabled:{backup}",
                    Name = Path.GetFileName(original),
                    Command = original,
                    Location = DescribeFolder(IsCommonStartupPath(original)),
                    Detail = original,
                    Status = "Desativado",
                    Enabled = false,
                    RequiresAdministrator = IsCommonStartupPath(original)
                });
            }
        }
        catch (Exception exception) { Trace.WriteLine($"[dlrow] StartupService: arquivos de backup indisponíveis: {exception.Message}"); }
    }

    private static void ReadStartupFolder(List<StartupItem> items, CancellationToken cancellationToken)
    {
        var folders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)
        }.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!Directory.Exists(folder)) continue;
                foreach (var file in Directory.EnumerateFileSystemEntries(folder))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var info = new FileInfo(file);
                    // desktop.ini só guarda o nome traduzido da pasta; não é um programa que inicia.
                    if (info.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    items.Add(new StartupItem
                    {
                        Id = $"folder:{file}",
                        Name = info.Name,
                        Command = file,
                        Location = DescribeFolder(IsCommonStartupPath(file)),
                        Detail = file,
                        Status = "Ativo",
                        Enabled = true,
                        RequiresAdministrator = IsCommonStartupPath(file)
                    });
                }
            }
            catch (Exception exception) { Trace.WriteLine($"[dlrow] StartupService: pasta {folder} indisponível: {exception.Message}"); }
        }
    }

    /// <summary>De onde o Windows lê a entrada do Registro, dito para quem usa o computador.</summary>
    private static string DescribeScope(string hiveName) => hiveName == "HKLM" ? "Todos os usuários" : "Seu usuário";

    private static string DescribeFolder(bool common) => common ? "Pasta Inicializar de todos" : "Pasta Inicializar";

    /// <summary>
    /// Verdadeiro para um caminho dentro da pasta Inicializar de todos os usuários. O nome da pasta
    /// não traz "Common" (fica em ProgramData), então a comparação é com o caminho que o Windows informa.
    /// </summary>
    private static bool IsCommonStartupPath(string path)
    {
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
        return common.Length > 0
            && path.Trim().StartsWith(common.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static StartupActionResult SetEnabled(StartupItem item, bool enabled, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (item.Id.StartsWith("run:", StringComparison.OrdinalIgnoreCase))
            return SetRunValue(item, enabled, cancellationToken);
        if (item.Id.StartsWith("disabled:", StringComparison.OrdinalIgnoreCase))
            return RestoreRunValue(item, cancellationToken);
        if (item.Id.StartsWith("folder:", StringComparison.OrdinalIgnoreCase))
            return SetFolderEntry(item, enabled);
        if (item.Id.StartsWith("folder-disabled:", StringComparison.OrdinalIgnoreCase))
            return RestoreFolderEntry(item);
        return new(false, "Entrada de inicialização desconhecida.");
    }

    private static StartupActionResult SetRunValue(StartupItem item, bool enabled, CancellationToken cancellationToken)
    {
        if (enabled) return new(true, $"{item.Name} já abre com o Windows.");
        var parts = item.Id.Split(':', 3);
        if (parts.Length != 3) return new(false, "Identificador de inicialização inválido.");
        var hiveName = parts[1];
        var valueName = parts[2];
        var root = hiveName == "HKLM" ? Registry.LocalMachine : Registry.CurrentUser;
        if (hiveName == "HKLM")
        {
            try { ProcessRunner.EnsureAdministrator(); }
            catch (Exception exception) { return new(false, "Desativar esta inicialização exige Administrador.", exception.Message); }
        }

        try
        {
            using var source = root.OpenSubKey(RunPath);
            var value = source?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value is null) return new(false, $"{item.Name}: entrada não encontrada.");
            using var backup = Registry.CurrentUser.CreateSubKey($"{DisabledRoot}\\{hiveName}");
            if (backup is null) return new(false, "Não foi possível criar o backup da inicialização.");
            if (source is null) return new(false, $"{item.Name}: chave Run não encontrada.");
            var kind = source.GetValueKind(valueName);
            backup.SetValue(valueName, value, kind);
            using var writable = root.OpenSubKey(RunPath, writable: true);
            if (writable is null) return new(false, $"{item.Name}: chave Run sem permissão de escrita.");
            writable.DeleteValue(valueName, throwOnMissingValue: false);
            return new(true, $"{item.Name} não abre mais com o Windows.", "O comando ficou guardado no Aetheris.");
        }
        catch (Exception exception) { return new(false, $"{item.Name}: não foi possível desativar.", exception.Message); }
    }

    private static StartupActionResult RestoreRunValue(StartupItem item, CancellationToken cancellationToken)
    {
        var parts = item.Id.Split(':', 3);
        if (parts.Length != 3) return new(false, "Identificador de backup inválido.");
        var hiveName = parts[1];
        var valueName = parts[2];
        var root = hiveName == "HKLM" ? Registry.LocalMachine : Registry.CurrentUser;
        if (hiveName == "HKLM")
        {
            try { ProcessRunner.EnsureAdministrator(); }
            catch (Exception exception) { return new(false, "Habilitar esta inicialização exige Administrador.", exception.Message); }
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var backup = Registry.CurrentUser.OpenSubKey($"{DisabledRoot}\\{hiveName}");
            if (backup is null) return new(false, $"{item.Name}: backup não encontrado.");
            var value = backup.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value is null) return new(false, $"{item.Name}: backup não encontrado.");
            var kind = backup.GetValueKind(valueName);
            using var writable = root.CreateSubKey(RunPath);
            if (writable is null) return new(false, $"{item.Name}: chave Run sem permissão de escrita.");
            writable.SetValue(valueName, value, kind);
            using var cleanup = Registry.CurrentUser.OpenSubKey($"{DisabledRoot}\\{hiveName}", writable: true);
            cleanup?.DeleteValue(valueName, throwOnMissingValue: false);
            return new(true, $"{item.Name} voltou a abrir com o Windows.");
        }
        catch (Exception exception) { return new(false, $"{item.Name}: não foi possível habilitar.", exception.Message); }
    }

    private static StartupActionResult RestoreFolderEntry(StartupItem item)
    {
        var backup = item.Id["folder-disabled:".Length..];
        var metadata = backup + ".source";
        if (!File.Exists(backup) || !File.Exists(metadata)) return new(false, $"{item.Name}: backup não encontrado.");
        try
        {
            var original = File.ReadAllText(metadata).Trim();
            if (string.IsNullOrWhiteSpace(original)) return new(false, $"{item.Name}: caminho original inválido.");
            if (File.Exists(original) || Directory.Exists(original)) return new(false, $"{item.Name}: já existe um item no caminho original.");
            if (item.RequiresAdministrator) ProcessRunner.EnsureAdministrator();
            Directory.CreateDirectory(Path.GetDirectoryName(original)!);
            File.Move(backup, original);
            File.Delete(metadata);
            return new(true, $"{item.Name} voltou a abrir com o Windows.");
        }
        catch (Exception exception) { return new(false, $"{item.Name}: não foi possível restaurar.", exception.Message); }
    }

    private static StartupActionResult SetFolderEntry(StartupItem item, bool enabled)
    {
        if (enabled) return new(true, $"{item.Name} já abre com o Windows.");
        if (item.RequiresAdministrator)
        {
            try { ProcessRunner.EnsureAdministrator(); }
            catch (Exception exception) { return new(false, "Desativar esta entrada exige Administrador.", exception.Message); }
        }
        var original = item.Command;
        if (!File.Exists(original) && !Directory.Exists(original)) return new(false, $"{item.Name}: arquivo não encontrado.");
        try
        {
            var backupFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DlrowOptimizer", "DisabledStartupFiles");
            Directory.CreateDirectory(backupFolder);
            var destination = Path.Combine(backupFolder, Path.GetFileName(original));
            if (File.Exists(destination)) destination = Path.Combine(backupFolder, Guid.NewGuid().ToString("N") + "-" + Path.GetFileName(original));
            File.Move(original, destination);
            File.WriteAllText(destination + ".source", original);
            return new(true, $"{item.Name} não abre mais com o Windows.", "O comando ficou guardado no Aetheris.");
        }
        catch (Exception exception) { return new(false, $"{item.Name}: não foi possível desativar o arquivo.", exception.Message); }
    }
}
