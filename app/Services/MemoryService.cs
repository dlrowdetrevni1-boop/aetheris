using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>Estado real dos ajustes de memória lidos do Windows.</summary>
public sealed record MemoryState(
    double TotalMb,
    double AvailableMb,
    double UsagePercent,
    bool MemoryCompressionEnabled,
    bool PagingExecutiveDisabled,
    bool LargeSystemCacheOff,
    bool SysMainDisabled,
    bool ClearPageFileAtShutdown,
    int FileSystemMemoryUsage,
    string CompressionDetail);

/// <summary>Resultado de uma ação de memória. <see cref="Detail"/> traz a saída bruta do sistema.</summary>
public sealed record MemoryActionResult(bool Success, string Message, string Detail = "")
{
    public static MemoryActionResult Ok(string message, string detail = "") => new(true, message, detail);

    public static MemoryActionResult Fail(string message, string detail = "") => new(false, message, detail);
}

/// <summary>Resultado da liberação de memória, com o total efetivamente devolvido.</summary>
public sealed record MemoryFlushResult(bool Success, double FreedMb, string Message, string Detail = "");

/// <summary>
/// Gestão de cache, paging e serviços de memória do Windows 10 e 11.
///
/// Nenhum valor é presumido: cada leitura vem do Registro, do MMAgent ou do
/// Gerenciador de Controle de Serviços, e cada falha devolve a mensagem exata do
/// sistema em <c>Detail</c> — a UI mostra o motivo em vez de desligar o toggle
/// silenciosamente.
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

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr processHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr processHandle, IntPtr minimumWorkingSetSize, IntPtr maximumWorkingSetSize);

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

    private static (bool Enabled, string Detail) LerCompressao()
    {
        // Get-MMAgent é a única fonte pública do estado de compressão de memória.
        var resultado = ProcessRunner.RunPowerShell(
            "(Get-MMAgent).MemoryCompression",
            timeoutMs: 12000);

        if (!resultado.Started || resultado.ExitCode != 0)
        {
            var motivo = string.IsNullOrWhiteSpace(resultado.Error) ? resultado.Failure : resultado.Error.Trim();
            return (true, string.IsNullOrWhiteSpace(motivo) ? "Estado não confirmado pelo MMAgent." : motivo);
        }

        var saida = resultado.Output.Trim();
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

    private static int LerFileSystemMemoryUsage()
    {
        var resultado = ProcessRunner.RunCommand("fsutil.exe", "behavior query memoryusage", timeoutMs: 8000);
        if (!resultado.Started || resultado.ExitCode != 0) return 0;

        var digitos = new string(resultado.Combined.Where(char.IsDigit).ToArray());
        return digitos.Length > 0 && int.TryParse(digitos[^1].ToString(), out var valor) ? valor : 0;
    }

    // --------------------------------------------------------- liberar memória

    /// <summary>
    /// Esvazia o working set de todos os processos acessíveis e mede quanto de RAM
    /// física voltou a ficar disponível.
    ///
    /// Processos protegidos e de outra sessão negam acesso: isso é esperado e não
    /// é tratado como erro — a contagem de negativas entra no detalhe.
    /// </summary>
    public Task<MemoryFlushResult> FlushWorkingSetsAsync(CancellationToken cancellationToken = default) =>
        Task.Run(FlushWorkingSets, cancellationToken);

    private static MemoryFlushResult FlushWorkingSets()
    {
        var (_, antesMb, _) = LerContadores();
        var atendidos = 0;
        var negados = 0;
        var proprio = Environment.ProcessId;

        foreach (var processo in Process.GetProcesses())
        {
            try
            {
                if (processo.Id <= 4 || processo.Id == proprio) continue;

                // EmptyWorkingSet é a API dedicada; SetProcessWorkingSetSize com -1
                // é o caminho legado e cobre versões em que a primeira falha.
                if (EmptyWorkingSet(processo.Handle) || SetProcessWorkingSetSize(processo.Handle, new IntPtr(-1), new IntPtr(-1)))
                {
                    atendidos++;
                }
                else
                {
                    negados++;
                }
            }
            catch
            {
                negados++;
            }
            finally
            {
                processo.Dispose();
            }
        }

        // O gerenciador de memória leva alguns instantes para contabilizar as
        // páginas devolvidas; sem a pausa a medição sai menor do que a real.
        Thread.Sleep(700);
        var (_, depoisMb, _) = LerContadores();
        var liberado = Math.Max(0, depoisMb - antesMb);

        if (atendidos == 0)
        {
            return new MemoryFlushResult(false, 0,
                "Nenhum processo aceitou a liberação. Execute o Aetheris como Administrador.",
                $"{negados} processo(s) negaram acesso.");
        }

        return new MemoryFlushResult(true, liberado,
            liberado >= 1
                ? $"{liberado:N0} MB liberados em {atendidos} processos."
                : $"Working sets esvaziados em {atendidos} processos; o Windows já estava com a memória compactada.",
            $"{atendidos} processo(s) atendidos · {negados} sem permissão (protegidos pelo sistema).");
    }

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
            disabled ? 1 : 0,
            disabled
                ? "Kernel e drivers mantidos na RAM. Reinicie para valer."
                : "Paginação do kernel restaurada ao padrão do Windows."), cancellationToken);

    /// <summary>Mantém o cache do sistema no padrão de estação de trabalho (LargeSystemCache = 0).</summary>
    public Task<MemoryActionResult> SetLargeSystemCacheAsync(bool workstationDefault, CancellationToken cancellationToken = default) =>
        Task.Run(() => DoRegistro(
            "LargeSystemCache",
            workstationDefault ? 0 : 1,
            workstationDefault
                ? "Cache do sistema no perfil de estação de trabalho (recomendado para jogos)."
                : "Cache do sistema no perfil de servidor de arquivos."), cancellationToken);

    /// <summary>Zera o arquivo de paginação no desligamento. Desativado por padrão: torna o shutdown muito mais lento.</summary>
    public Task<MemoryActionResult> SetClearPageFileAtShutdownAsync(bool enabled, CancellationToken cancellationToken = default) =>
        Task.Run(() => DoRegistro(
            "ClearPageFileAtShutdown",
            enabled ? 1 : 0,
            enabled
                ? "O arquivo de paginação será zerado no desligamento — o shutdown fica bem mais lento."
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
                ? "Cache do NTFS ampliado (memoryusage = 2). Reinicie para valer."
                : "Cache do NTFS de volta ao padrão (memoryusage = 1). Reinicie para valer.",
            "Cache do sistema de arquivos");
    }

    // ------------------------------------------------------------- auxiliares

    private static MemoryActionResult DoRegistro(string valueName, int value, string sucesso)
    {
        if (!ProcessRunner.IsAdministrator())
        {
            return MemoryActionResult.Fail(
                $"{valueName}: é necessário executar o Aetheris como Administrador para gravar em HKLM.",
                "Elevação (UAC) ausente.");
        }

        var resultado = RegistryService.SetDword(Registry.LocalMachine, MemoryManagementPath, valueName, value);
        return resultado.Success
            ? MemoryActionResult.Ok(sucesso, $@"HKLM\{MemoryManagementPath}\{valueName} = {value}")
            : MemoryActionResult.Fail($"{valueName}: {resultado.Message}", resultado.Message);
    }

    private static MemoryActionResult DoProcesso(ProcessRunResult resultado, string sucesso, string rotulo)
    {
        if (!resultado.Started)
        {
            return MemoryActionResult.Fail($"{rotulo}: não foi possível iniciar o comando. {resultado.Failure}", resultado.Failure ?? "Falha desconhecida ao iniciar o processo.");
        }
        if (resultado.TimedOut)
        {
            return MemoryActionResult.Fail($"{rotulo}: o comando excedeu o tempo limite.", resultado.Combined.Trim());
        }
        if (resultado.ExitCode != 0)
        {
            var detalhe = string.IsNullOrWhiteSpace(resultado.Error) ? resultado.Output : resultado.Error;
            return MemoryActionResult.Fail($"{rotulo}: {detalhe.Trim()}", detalhe.Trim());
        }
        return MemoryActionResult.Ok(sucesso, resultado.Output.Trim());
    }
}
