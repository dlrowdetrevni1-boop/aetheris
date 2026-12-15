using System.Diagnostics;
using System.IO;

namespace DlrowOptimizer;

/// <summary>Alvo de limpeza exposto na sub-aba LIMPEZA.</summary>
public enum CleanupTarget
{
    ShaderCache,
    TemporaryFiles,
    EventLogs,
    Prefetch,
    RecycleBin,
    WindowsUpdateCache
}

/// <summary>Resultado rico de uma operação de limpeza, pronto para a UI.</summary>
public sealed record CleanupResult(bool Success, string Message, long BytesFreed)
{
    public string FormattedBytes => CleanupService.FormatBytes(BytesFreed);

    public static CleanupResult Ok(string message, long bytesFreed) => new(true, message, bytesFreed);
    public static CleanupResult Fail(string message) => new(false, message, 0);
}

/// <summary>Descritor estático de um alvo: rótulo, detalhe e pastas envolvidas.</summary>
public sealed record CleanupTargetInfo(CleanupTarget Target, string Title, string Detail, IReadOnlyList<string> Paths, bool RequiresAdministrator);

/// <summary>
/// Limpeza de caches e temporários do Windows.
///
/// Regras de projeto:
/// * nada é feito na thread de UI — todo o I/O roda em <c>Task.Run</c>;
/// * arquivos em uso são ignorados individualmente, sem abortar a operação inteira;
/// * apenas caches recriáveis pelo Windows são tocados — nenhum diretório de usuário,
///   perfil ou instalação é removido;
/// * a pasta raiz é preservada (esvaziada, não excluída), porque o Windows depende
///   da existência de %TEMP%, Prefetch e SoftwareDistribution\Download.
/// </summary>
public sealed class CleanupService
{
    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string WinDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>Catálogo dos alvos suportados, na ordem em que a UI os apresenta.</summary>
    public static IReadOnlyList<CleanupTargetInfo> Targets { get; } = new[]
    {
        new CleanupTargetInfo(
            CleanupTarget.ShaderCache,
            "Cache DirectX / Shader",
            "Esvazia D3DSCache e NVIDIA DXCache. O Windows e o driver recompilam os shaders no próximo jogo.",
            new[] { Path.Combine(Local, "D3DSCache"), Path.Combine(Local, "NVIDIA", "DXCache"), Path.Combine(Local, "NVIDIA", "GLCache") },
            RequiresAdministrator: false),

        new CleanupTargetInfo(
            CleanupTarget.TemporaryFiles,
            "Temporários do sistema e do usuário",
            "Esvazia %TEMP% e %WINDIR%\\Temp. Arquivos abertos por processos ativos são preservados.",
            new[] { Path.GetTempPath(), Path.Combine(WinDir, "Temp") },
            RequiresAdministrator: true),

        new CleanupTargetInfo(
            CleanupTarget.EventLogs,
            "Logs do Visualizador de Eventos",
            "Desativado por segurança: o Dlrow preserva os registros de auditoria do Windows.",
            Array.Empty<string>(),
            RequiresAdministrator: true),

        new CleanupTargetInfo(
            CleanupTarget.Prefetch,
            "Prefetch",
            "Esvazia %WINDIR%\\Prefetch. O Windows reconstrói os arquivos .pf conforme o uso.",
            new[] { Path.Combine(WinDir, "Prefetch") },
            RequiresAdministrator: true),

        new CleanupTargetInfo(
            CleanupTarget.RecycleBin,
            "Lixeira do Windows",
            "Executa Clear-RecycleBin em todas as unidades. A ação é definitiva.",
            Array.Empty<string>(),
            RequiresAdministrator: false),

        new CleanupTargetInfo(
            CleanupTarget.WindowsUpdateCache,
            "Cache do Windows Update",
            "Esvazia %WINDIR%\\SoftwareDistribution\\Download. Requer Administrador; o Windows baixa novamente se precisar.",
            new[] { Path.Combine(WinDir, "SoftwareDistribution", "Download") },
            RequiresAdministrator: true)
    };

    public static CleanupTargetInfo Describe(CleanupTarget target) => Targets.First(item => item.Target == target);

    // -------------------------------------------------------------- medição

    /// <summary>
    /// Calcula o tamanho de uma pasta recursivamente sem bloquear a UI.
    /// Diretórios inacessíveis são ignorados. Devolve 0 quando a pasta não existe.
    /// </summary>
    public Task<long> CalculateFolderSizeAsync(string path, CancellationToken cancellationToken = default) =>
        Task.Run(() => CalculateFolderSize(path, cancellationToken), cancellationToken);

    /// <summary>Soma o tamanho de todas as pastas de um alvo.</summary>
    public Task<long> CalculateTargetSizeAsync(CleanupTarget target, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            long total = 0;
            foreach (var path in Describe(target).Paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                total += CalculateFolderSize(path, cancellationToken);
            }
            return total;
        }, cancellationToken);

    private static long CalculateFolderSize(string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return 0;
        long total = 0;
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try { total += file.Length; }
                catch (Exception exception) { Trace.WriteLine($"[dlrow] CleanupService: arquivo inacessível {file.FullName}: {exception.Message}"); }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] CleanupService: tamanho de {path} indisponível: {exception.Message}");
        }
        return total;
    }

    // -------------------------------------------------------------- limpeza

    /// <summary>Executa a limpeza do alvo informado.</summary>
    public Task<CleanupResult> CleanAsync(
        CleanupTarget target,
        CancellationToken cancellationToken = default,
        bool destructiveActionConfirmed = false) => target switch
    {
        CleanupTarget.EventLogs => ClearEventLogsAsync(cancellationToken),
        CleanupTarget.RecycleBin => ClearRecycleBinAsync(cancellationToken, destructiveActionConfirmed),
        _ => CleanDirectoriesAsync(Describe(target), cancellationToken)
    };

    /// <summary>
    /// Esvazia uma pasta de forma resiliente: cada arquivo e subpasta é tratado
    /// isoladamente, arquivos em uso são apenas contabilizados como ignorados
    /// e a pasta raiz é preservada.
    /// </summary>
    public Task<CleanupResult> CleanDirectoryAsync(string path, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(path)) return CleanupResult.Fail("Caminho inválido.");
            if (!Directory.Exists(path)) return CleanupResult.Ok($"{Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar))} não existe neste Windows; nada a limpar.", 0);

            var stats = EmptyDirectory(path, cancellationToken);
            var message = BuildMessage(Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)), stats);
            return new CleanupResult(stats.Deleted > 0 || stats.Skipped == 0, message, stats.Bytes);
        }, cancellationToken);

    private Task<CleanupResult> CleanDirectoriesAsync(CleanupTargetInfo info, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            if (info.RequiresAdministrator && !ProcessRunner.IsAdministrator())
                return CleanupResult.Fail($"{info.Title}: execute o Aetheris como Administrador para limpar esta pasta.");

            var total = new CleanupStats();
            var touched = 0;
            foreach (var path in info.Paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Directory.Exists(path)) continue;
                touched++;
                total += EmptyDirectory(path, cancellationToken);
            }

            if (touched == 0) return CleanupResult.Ok($"{info.Title}: nenhuma das pastas existe neste Windows; nada foi alterado.", 0);
            return new CleanupResult(true, BuildMessage(info.Title, total), total.Bytes);
        }, cancellationToken);

    /// <summary>
    /// A limpeza global de logs foi desativada: apagar canais de auditoria não é
    /// necessário para otimizar desempenho e pode destruir evidências úteis de diagnóstico.
    /// </summary>
    public Task<CleanupResult> ClearEventLogsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(CleanupResult.Fail(
            "Limpeza de logs desativada por segurança. Os registros de auditoria do Windows foram preservados."));
    }

    /// <summary>Esvazia a Lixeira em todas as unidades via PowerShell nativo.</summary>
    public async Task<CleanupResult> ClearRecycleBinAsync(
        CancellationToken cancellationToken = default,
        bool confirmed = false)
    {
        if (!confirmed)
            return CleanupResult.Fail("Esvaziar a Lixeira exige confirmação explícita. Nenhum item foi removido.");

        var result = await ProcessRunner.RunPowerShellAsync(
            "Clear-RecycleBin -Force -ErrorAction Stop",
            elevated: false,
            timeoutMs: 60000,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.Success) return CleanupResult.Ok("Lixeira do Windows esvaziada.", 0);

        // Clear-RecycleBin devolve erro quando a lixeira já está vazia — isso não é falha.
        if (result.Combined.Contains("empty", StringComparison.OrdinalIgnoreCase) ||
            result.Combined.Contains("vazia", StringComparison.OrdinalIgnoreCase) ||
            result.Combined.Contains("vazio", StringComparison.OrdinalIgnoreCase))
            return CleanupResult.Ok("A Lixeira já estava vazia.", 0);

        return CleanupResult.Fail($"Lixeira: {result.FriendlyMessage}");
    }

    // --------------------------------------------------------------- interno

    private readonly record struct CleanupStats(int Deleted, int Skipped, long Bytes)
    {
        public static CleanupStats operator +(CleanupStats left, CleanupStats right) =>
            new(left.Deleted + right.Deleted, left.Skipped + right.Skipped, left.Bytes + right.Bytes);
    }

    private static CleanupStats EmptyDirectory(string path, CancellationToken cancellationToken)
    {
        var deleted = 0;
        var skipped = 0;
        long bytes = 0;

        DirectoryInfo root;
        try { root = new DirectoryInfo(path); } catch { return new CleanupStats(0, 1, 0); }

        IEnumerable<FileSystemInfo> entries;
        try { entries = root.EnumerateFileSystemInfos(); }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] CleanupService: não foi possível enumerar {path}: {exception.Message}");
            return new CleanupStats(0, 1, 0);
        }

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (entry is FileInfo file)
                {
                    var size = SafeLength(file);
                    file.Attributes = FileAttributes.Normal;
                    file.Delete();
                    deleted++;
                    bytes += size;
                }
                else if (entry is DirectoryInfo directory)
                {
                    // Links simbólicos e junctions nunca são seguidos.
                    if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) { skipped++; continue; }
                    var size = CalculateFolderSize(directory.FullName, cancellationToken);
                    directory.Delete(recursive: true);
                    deleted++;
                    bytes += size;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (IOException) { skipped++; }                    // arquivo em uso
            catch (UnauthorizedAccessException) { skipped++; }     // protegido pelo Windows
            catch (Exception exception)
            {
                skipped++;
                Trace.WriteLine($"[dlrow] CleanupService: {entry.FullName} ignorado: {exception.Message}");
            }
        }

        return new CleanupStats(deleted, skipped, bytes);
    }

    private static long SafeLength(FileInfo file)
    {
        try { return file.Length; } catch { return 0; }
    }

    private static string BuildMessage(string label, CleanupStats stats)
    {
        if (stats.Deleted == 0 && stats.Skipped == 0) return $"{label}: já estava vazio.";
        var text = $"{label}: {stats.Deleted} item(ns) removido(s), {FormatBytes(stats.Bytes)} liberados";
        return stats.Skipped > 0
            ? text + $"; {stats.Skipped} em uso pelo Windows foram preservados."
            : text + ".";
    }

    /// <summary>Formata bytes em unidade legível pt-BR.</summary>
    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0
            ? $"{value:0} {units[unit]}"
            : string.Format(System.Globalization.CultureInfo.GetCultureInfo("pt-BR"), "{0:0.##} {1}", value, units[unit]);
    }
}
