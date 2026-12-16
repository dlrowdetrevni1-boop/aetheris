using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>
/// Estado real dos ajustes de memória lidos do Windows. A compressão e o cache do NTFS vêm
/// de comandos que podem falhar; nesse caso o valor é nulo, nunca um palpite.
/// </summary>
public sealed record MemoryState(
    double TotalMb,
    double AvailableMb,
    double UsagePercent,
    bool? MemoryCompressionEnabled,
    bool PagingExecutiveDisabled,
    bool LargeSystemCacheOff,
    bool SysMainDisabled,
    bool ClearPageFileAtShutdown,
    int? FileSystemMemoryUsage,
    string CompressionDetail);

/// <summary>Resultado de uma ação de memória. <see cref="Detail"/> traz a saída bruta do sistema.</summary>
public sealed record MemoryActionResult(bool Success, string Message, string Detail = "")
{
    public static MemoryActionResult Ok(string message, string detail = "") => new(true, message, detail);

    public static MemoryActionResult Fail(string message, string detail = "") => new(false, message, detail);
}

/// <summary>
/// Gestão de cache, paging e serviços de memória do Windows 10 e 11.
///
/// Nenhum valor é presumido: cada leitura vem do Registro, do MMAgent ou do
/// Gerenciador de Controle de Serviços. Nos ajustes da tela Memória, cada falha
/// devolve uma frase em português que a UI mostra, em vez de desligar o toggle
/// silenciosamente, e a saída exata do sistema vai para o log.
/// </summary>
public sealed class MemoryService
{
    private const string MemoryManagementPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management";

    // ------------------------------------------------------------ P/Invoke

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    // ---------------------------------------------------------------- leitura

    /// <summary>Lê o estado atual da memória e dos ajustes relacionados.</summary>
    public Task<MemoryState> ReadStateAsync(CancellationToken cancellationToken = default) =>
        Task.Run(Ler, cancellationToken);

    private static MemoryState Ler()
    {
        var (totalMb, disponivelMb, carga) = LerContadores();

        var (compressaoAtiva, detalheCompressao) = LerCompressao();
        var pagingExecutive = RegistryService.ReadDwordOrDefault(Registry.LocalMachine, MemoryManagementPath, "DisablePagingExecutive", 0) == 1;
        var largeCache = RegistryService.ReadDwordOrDefault(Registry.LocalMachine, MemoryManagementPath, "LargeSystemCache", 0) == 0;
        var limparPagefile = RegistryService.ReadDwordOrDefault(Registry.LocalMachine, MemoryManagementPath, "ClearPageFileAtShutdown", 0) == 1;
        var sysMainDesativado = LerSysMainDesativado();
        var memoryUsage = LerFileSystemMemoryUsage();

        return new MemoryState(
            totalMb, disponivelMb, carga,
            compressaoAtiva, pagingExecutive, largeCache,
            sysMainDesativado, limparPagefile, memoryUsage, detalheCompressao);
    }

    private static (double TotalMb, double AvailableMb, double UsagePercent) LerContadores()
    {
        var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status)) return (0, 0, 0);

        var total = status.ullTotalPhys / 1024d / 1024d;
        var disponivel = status.ullAvailPhys / 1024d / 1024d;
        return (total, disponivel, status.dwMemoryLoad);
    }

    private static (bool? Enabled, string Detail) LerCompressao()
    {
        // Get-MMAgent é a única fonte pública do estado de compressão de memória.
        var resultado = ProcessRunner.RunPowerShell(
            "(Get-MMAgent).MemoryCompression",
            timeoutMs: 12000);

        var saida = resultado.Output.Trim();
        if (!resultado.Started || resultado.TimedOut || resultado.ExitCode != 0
            || !(saida.StartsWith("True", StringComparison.OrdinalIgnoreCase) || saida.StartsWith("False", StringComparison.OrdinalIgnoreCase)))
        {
            AppLogger.Warning("Get-MMAgent não informou a compressão de memória", resultado.FriendlyMessage);
            return (null, resultado.TimedOut
                ? "O Windows não respondeu a tempo sobre a compressão de memória."
                : "O Windows não informou o estado da compressão de memória.");
        }

        var ativa = saida.StartsWith("True", StringComparison.OrdinalIgnoreCase);
        return (ativa, ativa ? "Compressão de memória ativa (padrão do Windows)." : "Compressão de memória desativada.");
    }

    private static bool LerSysMainDesativado()
    {
        // Start = 4 no Registro do serviço significa desativado; é a leitura mais
        // barata e não depende do sc.exe nem de localização de mensagem.
        var inicio = RegistryService.ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\SysMain", "Start");
        return inicio == 4;
    }

    private static int? LerFileSystemMemoryUsage()
    {
        var resultado = ProcessRunner.RunCommand("fsutil.exe", "behavior query memoryusage", timeoutMs: 8000);
        if (!resultado.Started || resultado.TimedOut || resultado.ExitCode != 0)
        {
            AppLogger.Warning("fsutil não informou o cache do NTFS", resultado.FriendlyMessage);
            return null;
        }

        var digitos = new string(resultado.Combined.Where(char.IsDigit).ToArray());
        return digitos.Length > 0 && int.TryParse(digitos[^1].ToString(), out var valor) ? valor : null;
    }

    // --------------------------------------------------------- liberar memória

    // ------------------------------------------------------------- alterações

    /// <summary>Ativa ou desativa a compressão de memória via MMAgent.</summary>
    public async Task<MemoryActionResult> SetMemoryCompressionAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        var script = enabled ? "Enable-MMAgent -MemoryCompression" : "Disable-MMAgent -MemoryCompression";
        var resultado = await ProcessRunner.RunPowerShellAsync(script, elevated: true, timeoutMs: 20000, cancellationToken).ConfigureAwait(false);
        return DoProcesso(resultado,
            enabled ? "Compressão de memória reativada." : "Compressão de memória desativada.",
            "Compressão de memória");
    }

    /// <summary>Mantém o kernel e os drivers na RAM (DisablePagingExecutive).</summary>
    public Task<MemoryActionResult> SetPagingExecutiveAsync(bool disabled, CancellationToken cancellationToken = default) =>
        Task.Run(() => DoRegistro(
            "DisablePagingExecutive",
            "Núcleo do Windows na RAM",
            disabled ? 1 : 0,
            disabled
                ? "Kernel e drivers mantidos na RAM. Reinicie para valer."
                : "Paginação do kernel restaurada ao padrão do Windows."), cancellationToken);

    /// <summary>Mantém o cache do sistema no padrão de estação de trabalho (LargeSystemCache = 0).</summary>
    public Task<MemoryActionResult> SetLargeSystemCacheAsync(bool workstationDefault, CancellationToken cancellationToken = default) =>
        Task.Run(() => DoRegistro(
            "LargeSystemCache",
            "Cache do sistema",
            workstationDefault ? 0 : 1,
            workstationDefault
                ? "Cache do sistema no perfil de estação de trabalho (recomendado para jogos)."
                : "Cache do sistema no perfil de servidor de arquivos."), cancellationToken);

    /// <summary>Zera o arquivo de paginação no desligamento. Desativado por padrão: torna o shutdown muito mais lento.</summary>
    public Task<MemoryActionResult> SetClearPageFileAtShutdownAsync(bool enabled, CancellationToken cancellationToken = default) =>
        Task.Run(() => DoRegistro(
            "ClearPageFileAtShutdown",
            "Limpeza do arquivo de paginação",
            enabled ? 1 : 0,
            enabled
                ? "O arquivo de paginação será zerado no desligamento, e desligar o computador fica bem mais lento."
                : "Limpeza do arquivo de paginação desativada (padrão recomendado)."), cancellationToken);

    /// <summary>Desativa ou restaura o SysMain (Superfetch) quando o usuário solicita explicitamente.</summary>
    public async Task<MemoryActionResult> SetSysMainAsync(bool disabled, CancellationToken cancellationToken = default)
    {
        try
        {
            SystemSafeguard.EnsureServiceOperationAllowed("SysMain");
        }
        catch (InvalidOperationException exception)
        {
            return MemoryActionResult.Fail(exception.Message);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (disabled)
        {
            try { SystemSafeguard.EnsureServiceDisableAllowed("SysMain"); }
            catch (InvalidOperationException exception) { return MemoryActionResult.Fail(exception.Message); }

            var stop = await ProcessRunner.RunCommandAsync("sc.exe", "stop SysMain", elevated: true, timeoutMs: 25000, cancellationToken: cancellationToken).ConfigureAwait(false);
            // 1062 = o serviço já estava parado. Timeout ou processo não iniciado são falhas reais.
            if (!stop.Started || stop.TimedOut || stop.ExitCode is not (0 or 1062))
                return MemoryActionResult.Fail($"SysMain: não foi possível confirmar a parada do serviço (código {stop.ExitCode}).", stop.FriendlyMessage);

            cancellationToken.ThrowIfCancellationRequested();
            var configure = await ProcessRunner.RunCommandAsync("sc.exe", "config SysMain start= disabled", elevated: true, timeoutMs: 25000, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!configure.Started || configure.TimedOut || configure.ExitCode != 0)
                return MemoryActionResult.Fail("SysMain: a configuração de inicialização não foi aplicada.", configure.FriendlyMessage);

            var startType = RegistryService.ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\SysMain", "Start");
            var query = await ProcessRunner.RunCommandAsync("sc.exe", "query SysMain", elevated: false, timeoutMs: 5000, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (startType != 4 || !query.Started || query.TimedOut || !query.Combined.Contains("STOPPED", StringComparison.OrdinalIgnoreCase))
                return MemoryActionResult.Fail($"SysMain: estado final não confirmado (Start={startType}).", query.FriendlyMessage);

            return MemoryActionResult.Ok("SysMain parado e inicialização desativada; ambos os estados foram verificados.", configure.Combined.Trim());
        }

        var restoreConfig = await ProcessRunner.RunCommandAsync("sc.exe", "config SysMain start= auto", elevated: true, timeoutMs: 25000, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!restoreConfig.Started || restoreConfig.TimedOut || restoreConfig.ExitCode != 0)
            return MemoryActionResult.Fail("SysMain: não foi possível restaurar a inicialização automática.", restoreConfig.FriendlyMessage);

        cancellationToken.ThrowIfCancellationRequested();
        var start = await ProcessRunner.RunCommandAsync("sc.exe", "start SysMain", elevated: true, timeoutMs: 25000, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!start.Started || start.TimedOut || start.ExitCode is not (0 or 1056))
            return MemoryActionResult.Fail("SysMain: a inicialização automática foi configurada, mas o serviço não iniciou.", start.FriendlyMessage);

        var restoredStartType = RegistryService.ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\SysMain", "Start");
        var restoredQuery = await ProcessRunner.RunCommandAsync("sc.exe", "query SysMain", elevated: false, timeoutMs: 5000, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (restoredStartType != 2 || !restoredQuery.Started || restoredQuery.TimedOut || !restoredQuery.Combined.Contains("RUNNING", StringComparison.OrdinalIgnoreCase))
            return MemoryActionResult.Fail($"SysMain: estado restaurado não confirmado (Start={restoredStartType}).", restoredQuery.FriendlyMessage);

        return MemoryActionResult.Ok("SysMain restaurado para inicialização automática e execução confirmada.", restoreConfig.Combined.Trim());
    }

    /// <summary>Ajusta o perfil de memória do sistema de arquivos (fsutil behavior set memoryusage).</summary>
    public async Task<MemoryActionResult> SetFileSystemMemoryUsageAsync(bool aggressive, CancellationToken cancellationToken = default)
    {
        var valor = aggressive ? 2 : 1;
        var resultado = await ProcessRunner.RunCommandAsync(
            "fsutil.exe",
            $"behavior set memoryusage {valor}",
            elevated: true,
            timeoutMs: 15000,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return DoProcesso(resultado,
            aggressive
                ? "Cache do NTFS ampliado. Reinicie para valer."
                : "Cache do NTFS de volta ao padrão. Reinicie para valer.",
            "Cache do sistema de arquivos");
    }

    // ------------------------------------------------------------- auxiliares

    // O nome do valor e a saída bruta vão para o log; a frase mostrada fala do ajuste.
    private static MemoryActionResult DoRegistro(string valueName, string rotulo, int value, string sucesso)
    {
        if (!ProcessRunner.IsAdministrator())
        {
            return MemoryActionResult.Fail($"{rotulo}: é preciso abrir o Aetheris como administrador.");
        }

        var resultado = RegistryService.SetDword(Registry.LocalMachine, MemoryManagementPath, valueName, value);
        if (resultado.Success)
            return MemoryActionResult.Ok(sucesso, $@"HKLM\{MemoryManagementPath}\{valueName} = {value}");

        AppLogger.Warning($"Falha ao gravar {valueName}", resultado.Message);
        return MemoryActionResult.Fail($"{rotulo}: o Windows não aceitou a gravação.");
    }

    private static MemoryActionResult DoProcesso(ProcessRunResult resultado, string sucesso, string rotulo)
    {
        if (resultado.Success)
            return MemoryActionResult.Ok(sucesso, resultado.Output.Trim());

        AppLogger.Warning($"{rotulo}: o comando falhou", resultado.FriendlyMessage);
        if (!resultado.Started)
            return MemoryActionResult.Fail($"{rotulo}: o Windows não iniciou o comando.");
        if (resultado.TimedOut)
            return MemoryActionResult.Fail($"{rotulo}: o Windows não respondeu a tempo.");
        return MemoryActionResult.Fail($"{rotulo}: o Windows recusou a alteração.");
    }
}
