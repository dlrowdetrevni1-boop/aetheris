using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DlrowOptimizer;

/// <summary>Uma cópia de segurança e o momento, em UTC, em que foi feita.</summary>
public sealed record FileBackupInfo(string Path, DateTime TakenAtUtc);

/// <param name="TargetModified">Verdadeiro quando o arquivo já foi substituído pela cópia, conferido ou não.</param>
public sealed record FileBackupOperationResult(
    bool Success,
    string Message,
    string? TargetPath = null,
    string? BackupPath = null,
    bool TargetModified = false);

/// <summary>
/// Verified, atomic backup/restore for per-game configuration files. Keeps the historical
/// .dlrow-backup naming so existing user backups remain discoverable after the Aetheris rename.
/// </summary>
public sealed class FileBackupService
{
    private const string BackupSuffix = ".dlrow-backup-";
    private const string StampFormat = "yyyyMMdd-HHmmss-fff";

    public string CreateBackup(string filePath)
    {
        var target = Path.GetFullPath(filePath);
        if (!File.Exists(target))
            throw new FileNotFoundException("O arquivo de configuração não existe; nenhum backup foi criado.", target);

        var stamp = DateTime.UtcNow.ToString(StampFormat, CultureInfo.InvariantCulture);
        var backup = target + BackupSuffix + stamp + "-" + Guid.NewGuid().ToString("N")[..8];
        var checksumPath = backup + ".sha256";

        try
        {
            File.Copy(target, backup, overwrite: false);
            var originalHash = ComputeSha256(target);
            var backupHash = ComputeSha256(backup);
            if (!originalHash.Equals(backupHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("A verificação SHA-256 do backup não corresponde ao arquivo original.");

            File.WriteAllText(checksumPath, backupHash + Environment.NewLine, Encoding.ASCII);
            return backup;
        }
        catch
        {
            TryDelete(backup);
            TryDelete(checksumPath);
            throw;
        }
    }

    public FileBackupOperationResult RestoreLatest(string filePath)
    {
        var target = Path.GetFullPath(filePath);
        var directory = Path.GetDirectoryName(target);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return new(false, "A pasta da configuração não existe; nenhum arquivo foi alterado.", target);

        var candidates = FindBackups(target);
        if (candidates.Length == 0)
            return new(false, "Nenhum backup anterior foi encontrado; o arquivo original não foi alterado.", target);

        var failures = new List<string>();
        foreach (var backup in candidates)
        {
            var temporary = target + ".aetheris-restore-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var backupHash = ComputeSha256(backup);
                var checksumPath = backup + ".sha256";
                if (File.Exists(checksumPath))
                {
                    var expectedHash = File.ReadAllText(checksumPath, Encoding.ASCII).Trim();
                    if (!expectedHash.Equals(backupHash, StringComparison.OrdinalIgnoreCase))
                    {
                        failures.Add(Path.GetFileName(backup) + ": SHA-256 divergente");
                        continue;
                    }
                }

                File.Copy(backup, temporary, overwrite: false);
                if (!ComputeSha256(temporary).Equals(backupHash, StringComparison.OrdinalIgnoreCase))
                {
                    failures.Add(Path.GetFileName(backup) + ": cópia temporária não passou na verificação");
                    continue;
                }

                File.Move(temporary, target, overwrite: true);

                // O arquivo já mudou: daqui em diante nenhuma cópia mais antiga é tentada.
                string restoredHash;
                try
                {
                    restoredHash = ComputeSha256(target);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return new(false, "O arquivo foi substituído pela cópia, mas a verificação não pôde ser feita: " + exception.Message, target, backup, TargetModified: true);
                }

                if (!restoredHash.Equals(backupHash, StringComparison.OrdinalIgnoreCase))
                    return new(false, "O arquivo restaurado não passou na verificação SHA-256.", target, backup, TargetModified: true);

                return new(true, "Backup válido restaurado e verificado por SHA-256.", target, backup, TargetModified: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failures.Add(Path.GetFileName(backup) + ": " + exception.Message);
            }
            finally
            {
                TryDelete(temporary);
            }
        }

        return new(false,
            failures.Count == 0
                ? "Nenhum backup íntegro foi encontrado; o arquivo original não foi alterado."
                : "Nenhum backup íntegro pôde ser restaurado: " + string.Join(" | ", failures),
            target);
    }

    /// <summary>
    /// A cópia que <see cref="RestoreLatest"/> tentaria primeiro, com o momento em que foi feita,
    /// ou nulo quando o arquivo não tem cópia.
    /// </summary>
    public FileBackupInfo? FindLatest(string filePath)
    {
        var target = Path.GetFullPath(filePath);
        return FindBackups(target).FirstOrDefault() is { } backup
            ? new FileBackupInfo(backup, ReadStamp(target, backup))
            : null;
    }

    /// <summary>Apaga as cópias mais antigas, deixando as <paramref name="keep"/> mais recentes.</summary>
    public void Prune(string filePath, int keep)
    {
        var target = Path.GetFullPath(filePath);
        foreach (var backup in FindBackups(target).Skip(Math.Max(keep, 1))) Discard(backup);
    }

    /// <summary>
    /// Apaga uma cópia e a soma de verificação dela. Serve para quem acabou de restaurá-la: a
    /// cópia seguinte passa a ser a mais recente, e cada restauração volta um passo.
    /// </summary>
    public void Discard(string backupPath)
    {
        TryDelete(backupPath);
        TryDelete(backupPath + ".sha256");
    }

    /// <summary>
    /// As cópias de um arquivo, da mais nova para a mais antiga: é a ordem em que a restauração
    /// as tenta. Vale o momento em que a cópia foi feita, que está no nome dela. A data de
    /// modificação não serve, porque copiar um arquivo preserva a data do original.
    /// </summary>
    private static string[] FindBackups(string target)
    {
        var directory = Path.GetDirectoryName(target);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return [];

        return Directory.EnumerateFiles(directory, Path.GetFileName(target) + BackupSuffix + "*", SearchOption.TopDirectoryOnly)
            .Where(path => !path.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(backup => ReadStamp(target, backup))
            .ThenByDescending(backup => backup, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    // O nome da cópia traz o momento em que ela foi feita; sem ele, vale a data de criação do arquivo.
    private static DateTime ReadStamp(string target, string backup)
    {
        var stamp = backup[(target.Length + BackupSuffix.Length)..];
        return stamp.Length >= StampFormat.Length &&
               DateTime.TryParseExact(stamp[..StampFormat.Length], StampFormat, CultureInfo.InvariantCulture,
                   DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var taken)
            ? taken
            : File.GetCreationTimeUtc(backup);
    }

    public static string ComputeSha256(string filePath) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(filePath)));

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
