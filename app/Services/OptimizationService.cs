using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>Resultado de uma ação do painel Optimization.</summary>
public sealed record OptimizationActionResult(bool Success, string Message, string Detail = "")
{
    public static OptimizationActionResult Ok(string message, string detail = "") => new(true, message, detail);
    public static OptimizationActionResult Fail(string message, string detail = "") => new(false, message, detail);
}

/// <summary>
/// Aplica e reverte os itens de <see cref="OptimizationItem"/>. Cada operação tem o
/// par exato de aplicação e restauração, e o par bate com o que o
/// <see cref="SystemStateInspector"/> lê — se não batesse, o painel ficaria oscilando
/// entre "aplicado" e "não aplicado" a cada releitura.
///
/// Nenhum item de segurança do Windows é tocado aqui: a Matriz de Cobertura mantém
/// Defender, Firewall, SmartScreen, AMSI, HVCI, BitLocker, UAC, Spectre e HDCP fora
/// do alcance do otimizador.
/// </summary>
public sealed class OptimizationService
{
    private const string MultimediaProfile = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
    private const string PowerThrottlingPath = @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling";

    /// <summary>Cria um ponto de restauração do sistema antes de qualquer lote de alterações.</summary>
    public async Task<OptimizationActionResult> CreateRestorePointAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            ProcessRunner.EnsureAdministrator();
        }
        catch (Exception exception)
        {
            return OptimizationActionResult.Fail("Criar ponto de restauração exige privilégio de administrador.", exception.Message);
        }

        // Não habilita a Proteção do Sistema nem altera SystemRestorePointCreationFrequency.
        // Essas são políticas persistentes do usuário e não devem ser modificadas silenciosamente.
        var script = "$cfg=Get-ItemProperty -Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\SystemRestore' -ErrorAction SilentlyContinue; " +
                     "if ($cfg.DisableSR -eq 1 -or $cfg.DisableConfig -eq 1) { throw 'A Proteção do Sistema está desativada por configuração do Windows.' }; " +
                     "Checkpoint-Computer -Description 'Aetheris' -RestorePointType 'MODIFY_SETTINGS'";
        var resultado = await ProcessRunner.RunPowerShellAsync(script, elevated: true, timeoutMs: 180000, cancellationToken).ConfigureAwait(false);

        if (resultado.Started && resultado.ExitCode == 0)
        {
            return OptimizationActionResult.Ok("Ponto de restauração criado pelo Windows.");
        }

        var detalhe = Detalhar(resultado);
        var motivo = detalhe.Contains("service", StringComparison.OrdinalIgnoreCase) || detalhe.Contains("serviço", StringComparison.OrdinalIgnoreCase)
            ? "A Proteção do Sistema parece desativada nesta máquina."
            : "O Windows recusou a criação do ponto.";
        return OptimizationActionResult.Fail($"Ponto de restauração não criado. {motivo}", detalhe);
    }

    /// <summary>Aplica a otimização do item.</summary>
    public Task<OptimizationActionResult> ApplyAsync(OptimizationItem item, CancellationToken cancellationToken = default) =>
        ExecutarAsync(item, aplicar: true, cancellationToken);

    /// <summary>Devolve o item ao padrão do Windows.</summary>
    public Task<OptimizationActionResult> RestoreAsync(OptimizationItem item, CancellationToken cancellationToken = default) =>
        ExecutarAsync(item, aplicar: false, cancellationToken);

    private async Task<OptimizationActionResult> ExecutarAsync(OptimizationItem item, bool aplicar, CancellationToken cancellationToken)
    {
        try
        {
            ProcessRunner.EnsureAdministrator();
        }
        catch (Exception exception)
        {
            return OptimizationActionResult.Fail($"{Nome(item)} exige privilégio de administrador.", exception.Message);
        }

        try
        {
            return item switch
            {
                OptimizationItem.Telemetry => await AjustarTelemetriaAsync(aplicar, cancellationToken).ConfigureAwait(false),
                OptimizationItem.Mmcss => GravarDword(MultimediaProfile, "SystemResponsiveness", aplicar ? 0 : 20, Nome(item)),
                OptimizationItem.NetworkThrottling => GravarDword(MultimediaProfile, "NetworkThrottlingIndex", aplicar ? unchecked((int)0xFFFFFFFF) : 10, Nome(item)),
                OptimizationItem.PowerThrottling => GravarDword(PowerThrottlingPath, "PowerThrottlingOff", aplicar ? 1 : 0, Nome(item)),
                OptimizationItem.Hibernation => await AjustarHibernacaoAsync(aplicar, cancellationToken).ConfigureAwait(false),
                OptimizationItem.MemoryCompression => await AjustarCompressaoMemoriaAsync(aplicar, cancellationToken).ConfigureAwait(false),
                OptimizationItem.SysMain => await AjustarServicoAsync("SysMain", "SysMain / Superfetch", aplicar, padrao: "auto", cancellationToken).ConfigureAwait(false),
                OptimizationItem.PrintSpooler => await AjustarServicoAsync("Spooler", "Spooler de Impressão", aplicar, padrao: "auto", cancellationToken).ConfigureAwait(false),
                OptimizationItem.WindowsSearch => await AjustarServicoAsync("WSearch", "Windows Search", aplicar, padrao: "delayed-auto", cancellationToken).ConfigureAwait(false),
                _ => OptimizationActionResult.Fail($"Item não suportado: {item}.")
            };
        }
        catch (OperationCanceledException)
        {
            return OptimizationActionResult.Fail($"{Nome(item)}: operação cancelada.");
        }
        catch (Exception exception)
        {
            return OptimizationActionResult.Fail($"{Nome(item)}: {exception.Message}", exception.ToString());
        }
    }

    private static async Task<OptimizationActionResult> AjustarTelemetriaAsync(bool aplicar, CancellationToken cancellationToken)
    {
        if (aplicar && SystemSafeguard.IsNeverDisableService("DiagTrack"))
            return OptimizationActionResult.Fail("Telemetria: operação bloqueada pela política de segurança do Dlrow. DiagTrack será preservado e nenhum serviço foi alterado.");

        var mensagens = new List<string>();
        var falhou = false;
        foreach (var servico in new[] { "DiagTrack", "dmwappushservice" })
        {
            var resultado = await AjustarServicoAsync(servico, servico, aplicar, padrao: "auto", cancellationToken).ConfigureAwait(false);
            mensagens.Add(resultado.Message);
            if (!resultado.Success) falhou = true;
        }
        var texto = string.Join(" ", mensagens);
        return falhou ? OptimizationActionResult.Fail(texto) : OptimizationActionResult.Ok(texto);
    }

    private static async Task<OptimizationActionResult> AjustarServicoAsync(string servico, string exibicao, bool aplicar, string padrao, CancellationToken cancellationToken)
    {
        try
        {
            SystemSafeguard.EnsureServiceOperationAllowed(servico);
            if (aplicar) SystemSafeguard.EnsureServiceDisableAllowed(servico);
        }
        catch (InvalidOperationException exception)
        {
            return OptimizationActionResult.Fail(exception.Message);
        }

        if (!RegistryService.KeyExists(Registry.LocalMachine, $@"SYSTEM\CurrentControlSet\Services\{servico}"))
        {
            return OptimizationActionResult.Fail($"{exibicao} não existe nesta instalação do Windows.");
        }

        var inicio = aplicar ? "disabled" : padrao;
        var config = await ProcessRunner.RunCommandAsync("sc.exe", $"config \"{servico}\" start= {inicio}", elevated: true, timeoutMs: 20000, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!config.Started || config.ExitCode != 0)
        {
            return OptimizationActionResult.Fail($"{exibicao}: não foi possível alterar a inicialização.", Detalhar(config));
        }

        var acao = aplicar ? "stop" : "start";
        var estado = await ProcessRunner.RunCommandAsync("sc.exe", $"{acao} \"{servico}\"", elevated: true, timeoutMs: 20000, cancellationToken: cancellationToken).ConfigureAwait(false);

        // 1056 = já em execução (válido para start); 1062 = já parado (válido para stop).
        // Não aceitar o mesmo código para ambas as operações nem ignorar timeout/processo não iniciado.
        if (!estado.Started || estado.TimedOut)
            return OptimizationActionResult.Fail($"{exibicao}: o comando {acao} não terminou corretamente.", Detalhar(estado));

        var toleravel = estado.ExitCode == 0
            || (acao == "stop" && estado.ExitCode == 1062)
            || (acao == "start" && estado.ExitCode == 1056);
        return toleravel
            ? OptimizationActionResult.Ok(aplicar
                ? $"{exibicao}: inicialização desativada e serviço parado."
                : $"{exibicao}: devolvido ao padrão ({padrao}).")
            : OptimizationActionResult.Fail($"{exibicao}: inicialização alterada, mas o serviço não respondeu ao comando {acao}.", Detalhar(estado));
    }

    private static async Task<OptimizationActionResult> AjustarHibernacaoAsync(bool aplicar, CancellationToken cancellationToken)
    {
        var resultado = await ProcessRunner.RunCommandAsync("powercfg.exe", aplicar ? "/hibernate off" : "/hibernate on", elevated: true, timeoutMs: 30000, cancellationToken: cancellationToken).ConfigureAwait(false);
        return resultado.Started && resultado.ExitCode == 0
            ? OptimizationActionResult.Ok(aplicar
                ? "Hibernação desativada e hiberfil.sys removido."
                : "Hibernação reativada pelo Windows.")
            : OptimizationActionResult.Fail("Não foi possível alterar a hibernação.", Detalhar(resultado));
    }

    private static async Task<OptimizationActionResult> AjustarCompressaoMemoriaAsync(bool aplicar, CancellationToken cancellationToken)
    {
        var script = aplicar ? "Disable-MMAgent -MemoryCompression" : "Enable-MMAgent -MemoryCompression";
        var resultado = await ProcessRunner.RunPowerShellAsync(script, elevated: true, timeoutMs: 30000, cancellationToken).ConfigureAwait(false);
        return resultado.Started && resultado.ExitCode == 0
            ? OptimizationActionResult.Ok(aplicar
                ? "Memory Compression desativada. Reinicie para o efeito completo."
                : "Memory Compression reativada.")
            : OptimizationActionResult.Fail("O Windows recusou a alteração de Memory Compression.", Detalhar(resultado));
    }

    private static OptimizationActionResult GravarDword(string caminho, string valor, int conteudo, string exibicao)
    {
        var resultado = RegistryService.SetDword(Registry.LocalMachine, caminho, valor, conteudo);
        return resultado.Success
            ? OptimizationActionResult.Ok($"{exibicao}: {valor} definido em 0x{unchecked((uint)conteudo):x}.")
            : OptimizationActionResult.Fail($"{exibicao}: não foi possível gravar {valor}.", resultado.Message);
    }

    private static string Nome(OptimizationItem item) => item switch
    {
        OptimizationItem.Telemetry => "Telemetry",
        OptimizationItem.Mmcss => "MMCSS",
        OptimizationItem.NetworkThrottling => "Network Throttling",
        OptimizationItem.PowerThrottling => "Power Throttling",
        OptimizationItem.Hibernation => "Hibernação",
        OptimizationItem.SysMain => "SysMain",
        OptimizationItem.MemoryCompression => "Memory Compression",
        OptimizationItem.PrintSpooler => "Spooler de Impressão",
        OptimizationItem.WindowsSearch => "Windows Search",
        _ => item.ToString()
    };

    private static string Detalhar(ProcessRunResult resultado)
    {
        var partes = new[] { resultado.Failure, resultado.Error, resultado.Output }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!.Trim());
        return string.Join(" ", partes);
    }
}
