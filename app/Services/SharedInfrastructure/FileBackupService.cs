using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DlrowOptimizer;

public sealed record FileBackupOperationResult(
    bool Success,
    string Message,
    string? TargetPath = null,
    string? BackupPath = null);

/// <summary>
/// Verified, atomic backup/restore for per-game configuration files. Keeps the historical
/// .dlrow-backup naming so existing user backups remain discoverable after the Aetheris rename.
/// </summary>
public sealed class FileBackupService
{
    private const string BackupSuffix = ".dlrow-backup-";

    public string CreateBackup(string filePath)
    {
        var target = Path.GetFullPath(filePath);
        if (!File.Exists(target))
            throw new FileNotFoundException("O arquivo de configuração não existe; nenhum backup foi criado.", target);

        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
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

        var fileName = Path.GetFileName(target);
        var candidates = Directory.EnumerateFiles(directory, fileName + BackupSuffix + "*", SearchOption.TopDirectoryOnly)
            .Where(path => !path.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToArray();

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
                if (!ComputeSha256(target).Equals(backupHash, StringComparison.OrdinalIgnoreCase))
                    return new(false, "O arquivo restaurado não passou na verificação SHA-256.", target, backup);

                return new(true, "Backup válido restaurado e verificado por SHA-256.", target, backup);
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

    public static string ComputeSha256(string filePath) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(filePath)));

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
