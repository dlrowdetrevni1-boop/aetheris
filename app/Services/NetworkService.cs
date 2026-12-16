using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>Estado lido da pilha TCP/IP e do DNS do adaptador ativo.</summary>
public sealed record NetworkState(
    bool NagleDisabled,
    bool AutoTuningNormal,
    bool BandwidthThrottlingDisabled,
    bool EcnEnabled,
    DnsState Dns);

/// <summary>Um par de servidores DNS públicos que o usuário pode escolher.</summary>
public sealed record DnsProfile(string Name, string Primary, string Secondary)
{
    /// <summary>O nome é o que um leitor de tela anuncia para o item da lista.</summary>
    public override string ToString() => Name;
}

/// <summary>
/// DNS IPv4 do adaptador que leva o tráfego para fora. <see cref="Manual"/> é nulo quando o
/// Registro não diz se os servidores foram digitados ou vieram do roteador;
/// <see cref="Profile"/> é o perfil conhecido que usa exatamente esses servidores.
/// </summary>
public sealed record DnsState(string? Adapter, IReadOnlyList<string> Servers, bool? Manual, DnsProfile? Profile)
{
    public static DnsState None { get; } = new(null, Array.Empty<string>(), null, null);
}

/// <summary>
/// Resultado de uma ação de rede. <see cref="Detail"/> contém apenas o diagnóstico
/// legível para a UI; a saída bruta de PowerShell é enviada ao Trace para depuração.
/// </summary>
public sealed record NetworkActionResult(bool Success, string Message, string Detail = "")
{
    public static NetworkActionResult Ok(string message, string detail = "") => new(true, message, detail);
    public static NetworkActionResult Fail(string message, string detail = "") => new(false, message, detail);
}

/// <summary>Resumo de um teste de ping. Os tempos valem só quando alguma resposta chegou.</summary>
public sealed record PingSummary(string Host, int Sent, int Received, double AverageMs, long MinMs, long MaxMs)
{
    public int Lost => Sent - Received;
}

/// <summary>
/// Ajustes de rede: DNS, Nagle, Auto-Tuning, Bandwidth Throttling e ECN.
///
/// Todas as gravações em HKLM passam pelo <see cref="RegistryService"/>, que abre a
/// subchave com <c>OpenSubKey(path, writable: true)</c> e cria o caminho quando
/// necessário. Antes de qualquer escrita, <see cref="ProcessRunner.EnsureAdministrator"/>
/// verifica a elevação e falha com mensagem legível — nunca com um toggle mudo.
/// </summary>
public sealed record NetworkAdvancedState(
    bool TaskOffloadingDisabled,
    bool NicPowerSavingDisabled,
    bool BuffersMaximized,
    bool RscDisabled,
    bool RssAndHeuristicsOptimized);

public sealed class NetworkService
{
    private const string TcpipParameters = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters";
    private const string TcpipInterfaces = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
    private const string MultimediaProfile = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
    private static string BufferBackupPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DlrowOptimizer", "network-buffer-backup.json");
    private sealed record NetworkBufferBackup(string Name, string Keyword, string Original, string NewValue);

    public bool HasBufferBackup => File.Exists(BufferBackupPath);

    /// <summary>Os perfis oferecidos na tela, na ordem em que aparecem.</summary>
    public static IReadOnlyList<DnsProfile> DnsProfiles { get; } = new DnsProfile[]
    {
        new("Cloudflare", "1.1.1.1", "1.0.0.1"),
        new("Google", "8.8.8.8", "8.8.4.4"),
        new("Quad9", "9.9.9.9", "149.112.112.112"),
        new("OpenDNS", "208.67.222.222", "208.67.220.220"),
        new("AdGuard", "94.140.14.14", "94.140.15.15")
    };

    // ------------------------------------------------------------------ leitura

    /// <summary>Lê o estado atual sem alterar nada.</summary>
    public Task<NetworkState> ReadStateAsync(CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        var nagle = LerNagleDesativado();
        var throttling = RegistryService.ReadDword(Registry.LocalMachine, MultimediaProfile, "NetworkThrottlingIndex") is int indice
            && unchecked((uint)indice) == 0xFFFFFFFF;

        const int netshTimeoutMs = 8000;
        var global = await ProcessRunner.RunCommandAsync("netsh.exe", "int tcp show global", elevated: false, timeoutMs: netshTimeoutMs).ConfigureAwait(false);
        // Sem resposta do netsh não há linha para casar: a falha diz o que aconteceu com ele.
        if (global.TimedOut)
            throw new InvalidOperationException($"O netsh não respondeu em {netshTimeoutMs / 1000} segundos e foi encerrado.");
        if (!global.Started) throw new InvalidOperationException(global.FriendlyMessage);
        var texto = global.Output + global.Error;
        // O netsh é localizado: o rótulo muda de idioma, mas o valor (normal,
        // disabled, enabled...) permanece em inglês. Por isso o casamento é feito
        // por linha, procurando o rótulo em pt-BR ou en-US e o valor após o ":".
        var autoTuning = CasarLinha(texto, new[] { "auto-tuning", "ajuste automático", "ajuste automatico" }, new[] { "normal" });
        var ecn = CasarLinha(texto, new[] { "ecn" }, new[] { "enabled", "habilitado", "ativado" });
        // Sem as duas linhas não há como saber o estado: melhor dizer que a leitura falhou do
        // que mostrar "desativado" para um ajuste que pode estar ligado.
        if (autoTuning is null || ecn is null)
        {
            var faltam = new List<string>();
            if (autoTuning is null) faltam.Add("o ajuste automático da janela");
            if (ecn is null) faltam.Add("o ECN");
            var codigo = global.ExitCode != 0 ? $"terminou com o código {global.ExitCode} e " : string.Empty;
            throw new InvalidOperationException($"O netsh {codigo}não informou {string.Join(" nem ", faltam)}.");
        }

        return new NetworkState(nagle, autoTuning.Value, throttling, ecn.Value, LerDns());
    }, cancellationToken);

    /// <summary>
    /// Procura uma linha "rótulo : valor" na saída do netsh em que o rótulo contenha um dos
    /// termos aceitos e diz se o valor começa por um dos esperados. Devolve nulo quando
    /// nenhuma linha tem o rótulo.
    /// </summary>
    private static bool? CasarLinha(string saida, string[] rotulos, string[] valores)
    {
        foreach (var linha in saida.Split('\n'))
        {
            var separador = linha.IndexOf(':');
            if (separador <= 0) continue;

            var rotulo = linha[..separador];
            var valor = linha[(separador + 1)..].Trim();
            if (!rotulos.Any(termo => rotulo.Contains(termo, StringComparison.OrdinalIgnoreCase))) continue;

            return valores.Any(esperado => valor.StartsWith(esperado, StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    /// <summary>Lê as mesmas interfaces que a gravação altera: as que têm endereço configurado.</summary>
    private static bool LerNagleDesativado()
    {
        foreach (var nome in RegistryService.EnumerateSubKeyNames(Registry.LocalMachine, TcpipInterfaces))
        {
            var caminho = $@"{TcpipInterfaces}\{nome}";
            if (TemIpConfigurado(caminho)
                && RegistryService.ReadDword(Registry.LocalMachine, caminho, "TcpAckFrequency") == 1
                && RegistryService.ReadDword(Registry.LocalMachine, caminho, "TCPNoDelay") == 1)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Interfaces sem endereço são GUIDs órfãos de adaptadores removidos ou nunca conectados.</summary>
    private static bool TemIpConfigurado(string caminho) =>
        RegistryService.ReadValue(Registry.LocalMachine, caminho, "DhcpIPAddress") is not null
        || RegistryService.ReadValue(Registry.LocalMachine, caminho, "IPAddress") is not null;

    private static DnsState LerDns()
    {
        try
        {
            var adaptador = AdaptadorAtivo();
            if (adaptador is null) return DnsState.None;

            var servidores = adaptador.GetIPProperties().DnsAddresses
                .Where(e => e.AddressFamily == AddressFamily.InterNetwork)
                .Select(e => e.ToString())
                .ToList();
            var perfil = DnsProfiles.FirstOrDefault(p =>
                servidores.Count == 2 && servidores.Contains(p.Primary) && servidores.Contains(p.Secondary));

            return new DnsState(adaptador.Name, servidores, LerDnsManual(adaptador), perfil);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] NetworkService não leu o DNS do adaptador ativo: {exception.Message}");
            return DnsState.None;
        }
    }

    /// <summary>
    /// O Windows guarda em <c>NameServer</c> os servidores digitados para a interface e deixa o
    /// valor vazio quando eles vêm do DHCP (esses ficam em <c>DhcpNameServer</c>).
    /// </summary>
    private static bool? LerDnsManual(NetworkInterface adaptador)
    {
        var caminho = $@"{TcpipInterfaces}\{adaptador.Id}";
        if (!RegistryService.KeyExists(Registry.LocalMachine, caminho)) return null;
        return !string.IsNullOrWhiteSpace(RegistryService.ReadString(Registry.LocalMachine, caminho, "NameServer"));
    }

    /// <summary>Os servidores digitados para a interface, na ordem; vazio quando o DNS vem do DHCP.</summary>
    private static IReadOnlyList<string> LerServidoresManuais(NetworkInterface adaptador)
    {
        var valor = RegistryService.ReadString(Registry.LocalMachine, $@"{TcpipInterfaces}\{adaptador.Id}", "NameServer") ?? string.Empty;
        return valor.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(servidor => IPAddress.TryParse(servidor, out var endereco) && endereco.AddressFamily == AddressFamily.InterNetwork)
            .ToList();
    }

    /// <summary>
    /// O adaptador que leva o tráfego para fora. Com Hyper-V, WSL ou uma VPN instalados há
    /// vários adaptadores ligados ao mesmo tempo, e com cabo e Wi-Fi juntos os dois têm gateway.
    /// Vale o que o Windows escolhe para a rota padrão, pela métrica; sem essa resposta, o
    /// primeiro com gateway IPv4.
    /// </summary>
    private static NetworkInterface? AdaptadorAtivo()
    {
        try
        {
            var ligados = NetworkInterface.GetAllNetworkInterfaces()
                .Where(a => a.OperationalStatus == OperationalStatus.Up
                            && a.NetworkInterfaceType != NetworkInterfaceType.Loopback
                            && a.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .ToList();
            if (GetBestInterface(0, out var indice) == 0
                && ligados.FirstOrDefault(a => IndiceIpv4(a) == indice) is { } melhor)
            {
                return melhor;
            }
            return ligados.FirstOrDefault(TemGatewayIpv4) ?? ligados.FirstOrDefault();
        }
        catch { return null; }
    }

    private static uint? IndiceIpv4(NetworkInterface adaptador)
    {
        try
        {
            return adaptador.GetIPProperties().GetIPv4Properties() is { } ipv4 ? (uint)ipv4.Index : null;
        }
        catch { return null; }
    }

    /// <summary>A interface da melhor rota até o destino; 0.0.0.0 é a rota padrão.</summary>
    [DllImport("iphlpapi.dll")]
    private static extern int GetBestInterface(uint dwDestAddr, out uint pdwBestIfIndex);

    private static bool TemGatewayIpv4(NetworkInterface adaptador)
    {
        try
        {
            return adaptador.GetIPProperties().GatewayAddresses
                .Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
        }
        catch { return false; }
    }

    // ---------------------------------------------------------------------- DNS

    /// <summary>
    /// Grava o par de servidores no adaptador ativo e confere relendo o adaptador. Se o
    /// secundário não passar, os servidores de antes voltam, para o adaptador não ficar só
    /// com o primário digitado.
    /// </summary>
    public async Task<NetworkActionResult> ApplyDnsAsync(DnsProfile profile)
    {
        var ativo = AdaptadorAtivo();
        if (ativo is null) return NetworkActionResult.Fail("Nenhum adaptador de rede ativo foi encontrado.");
        var adaptador = ativo.Name;
        var anteriores = LerServidoresManuais(ativo);

        var primeiro = await ExecutarAsync("netsh.exe", $"interface ip set dns name=\"{adaptador}\" static {profile.Primary} primary", $"DNS primário {profile.Primary}", "O Windows não gravou o DNS primário.").ConfigureAwait(false);
        if (!primeiro.Success) return primeiro;

        var segundo = await ExecutarAsync("netsh.exe", $"interface ip add dns name=\"{adaptador}\" {profile.Secondary} index=2", $"DNS secundário {profile.Secondary}", "O Windows não gravou o DNS secundário.").ConfigureAwait(false);
        if (!segundo.Success)
        {
            var reposto = await ReporDnsAsync(ativo, anteriores).ConfigureAwait(false);
            return NetworkActionResult.Fail(reposto
                ? "O Windows não gravou o DNS secundário. O DNS de antes foi reposto."
                : $"O Windows não gravou o DNS secundário, e o DNS de antes não voltou. {DescreverDnsGravado(ativo)}".TrimEnd(), segundo.Detail);
        }

        await ProcessRunner.RunCommandAsync("ipconfig.exe", "/flushdns", elevated: false, timeoutMs: 15000).ConfigureAwait(false);
        var confirmado = await ConfirmarDnsAsync(ativo.Id, servidores =>
            servidores.Count == 2 && servidores.Contains(profile.Primary) && servidores.Contains(profile.Secondary)).ConfigureAwait(false);
        return confirmado
            ? NetworkActionResult.Ok($"{adaptador} passou a usar o DNS {profile.Name}: {profile.Primary} e {profile.Secondary}.")
            : NetworkActionResult.Fail($"O Windows não passou a usar o DNS {profile.Name} em {adaptador}.");
    }

    public async Task<NetworkActionResult> RestoreDhcpAsync()
    {
        var ativo = AdaptadorAtivo();
        if (ativo is null) return NetworkActionResult.Fail("Nenhum adaptador de rede ativo foi encontrado.");
        var adaptador = ativo.Name;

        var resultado = await ExecutarAsync("netsh.exe", $"interface ip set dns name=\"{adaptador}\" dhcp", "DNS automático", "O Windows não voltou ao DNS automático.").ConfigureAwait(false);
        if (!resultado.Success) return resultado;

        await ProcessRunner.RunCommandAsync("ipconfig.exe", "/flushdns", elevated: false, timeoutMs: 15000).ConfigureAwait(false);
        return LerDnsManual(ativo) == false
            ? NetworkActionResult.Ok($"{adaptador} voltou a usar o DNS informado pela rede.")
            : NetworkActionResult.Fail($"O Windows não voltou ao DNS automático em {adaptador}.");
    }

    /// <summary>
    /// Põe de volta os servidores digitados de antes, ou o DNS automático quando não havia nenhum.
    /// Só diz que voltou depois de reler o que o Windows guardou para a interface.
    /// </summary>
    private static async Task<bool> ReporDnsAsync(NetworkInterface ativo, IReadOnlyList<string> anteriores)
    {
        const string falha = "O Windows não repôs o DNS de antes.";
        var adaptador = ativo.Name;
        if (anteriores.Count == 0)
        {
            await ExecutarAsync("netsh.exe", $"interface ip set dns name=\"{adaptador}\" dhcp", "DNS automático reposto", falha).ConfigureAwait(false);
            return LerDnsManual(ativo) == false;
        }

        var resultado = await ExecutarAsync("netsh.exe", $"interface ip set dns name=\"{adaptador}\" static {anteriores[0]} primary", $"DNS {anteriores[0]} reposto", falha).ConfigureAwait(false);
        for (var indice = 1; indice < anteriores.Count && resultado.Success; indice++)
            resultado = await ExecutarAsync("netsh.exe", $"interface ip add dns name=\"{adaptador}\" {anteriores[indice]} index={indice + 1}", $"DNS {anteriores[indice]} reposto", falha).ConfigureAwait(false);
        return LerServidoresManuais(ativo).SequenceEqual(anteriores, StringComparer.Ordinal);
    }

    /// <summary>Uma frase com o DNS que o Windows guardou para a interface, relido agora; vazia sem leitura.</summary>
    private static string DescreverDnsGravado(NetworkInterface ativo)
    {
        var manual = LerDnsManual(ativo);
        if (manual == false) return $"{ativo.Name} está com o DNS informado pela rede.";
        if (manual is null) return string.Empty;
        var servidores = LerServidoresManuais(ativo);
        return servidores.Count switch
        {
            0 => string.Empty,
            1 => $"{ativo.Name} está com o DNS {servidores[0]}.",
            _ => $"{ativo.Name} está com o DNS {string.Join(", ", servidores.SkipLast(1))} e {servidores[^1]}."
        };
    }

    /// <summary>
    /// Relê os servidores IPv4 em uso no adaptador até baterem com o pedido. O Windows pode
    /// levar um instante para refletir a gravação.
    /// </summary>
    private static async Task<bool> ConfirmarDnsAsync(string adaptadorId, Func<IReadOnlyList<string>, bool> confere)
    {
        for (var tentativa = 0; tentativa < 5; tentativa++)
        {
            if (tentativa > 0) await Task.Delay(400).ConfigureAwait(false);
            try
            {
                var adaptador = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(a => a.Id == adaptadorId);
                if (adaptador is null) return false;
                var servidores = adaptador.GetIPProperties().DnsAddresses
                    .Where(e => e.AddressFamily == AddressFamily.InterNetwork)
                    .Select(e => e.ToString())
                    .ToList();
                if (confere(servidores)) return true;
            }
            catch (NetworkInformationException exception)
            {
                Trace.WriteLine($"[dlrow] NetworkService não releu o DNS do adaptador: {exception.Message}");
            }
        }
        return false;
    }

    public async Task<NetworkActionResult> FlushDnsAsync()
    {
        var resultado = await ProcessRunner.RunCommandAsync("ipconfig.exe", "/flushdns", elevated: false, timeoutMs: 15000).ConfigureAwait(false);
        return resultado.ExitCode == 0 && resultado.Started
            ? NetworkActionResult.Ok("O cache de nomes do Windows foi limpo.")
            : NetworkActionResult.Fail("Não foi possível limpar o cache de nomes.", Detalhar(resultado));
    }

    // -------------------------------------------------------------------- Nagle

    public Task<NetworkActionResult> ApplyNagleAsync() => AjustarNagleAsync(desativar: true);

    public Task<NetworkActionResult> RestoreNagleAsync() => AjustarNagleAsync(desativar: false);

    private static Task<NetworkActionResult> AjustarNagleAsync(bool desativar) => Task.Run(() =>
    {
        try
        {
            ProcessRunner.EnsureAdministrator();
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Ajuste de Nagle sem privilégio de administrador", exception.Message);
            return NetworkActionResult.Fail("Este ajuste precisa do Aetheris aberto como administrador.");
        }

        var interfaces = RegistryService.EnumerateSubKeyNames(Registry.LocalMachine, TcpipInterfaces);
        if (interfaces.Count == 0)
        {
            return NetworkActionResult.Fail("Nenhuma interface TCP/IP foi encontrada no Registro.");
        }

        var alteradas = 0;
        var falhas = new List<string>();
        foreach (var nome in interfaces)
        {
            var caminho = $@"{TcpipInterfaces}\{nome}";

            // Ao desativar, só toca em interfaces com endereço configurado, para não poluir GUIDs
            // órfãos. Ao restaurar, limpa toda interface que tem os valores, mesmo sem endereço:
            // outro programa pode tê-los gravado ali.
            if (desativar ? !TemIpConfigurado(caminho) : !TemValoresNagle(caminho)) continue;

            var ack = desativar
                ? RegistryService.SetDword(Registry.LocalMachine, caminho, "TcpAckFrequency", 1)
                : RegistryService.DeleteValue(Registry.LocalMachine, caminho, "TcpAckFrequency");
            var delay = desativar
                ? RegistryService.SetDword(Registry.LocalMachine, caminho, "TCPNoDelay", 1)
                : RegistryService.DeleteValue(Registry.LocalMachine, caminho, "TCPNoDelay");

            if (ack.Success && delay.Success) alteradas++;
            else falhas.Add($"{nome}: {(ack.Success ? delay.Message : ack.Message)}");
        }

        if (falhas.Count > 0) AppLogger.Warning("Interfaces que recusaram o ajuste de Nagle", string.Join(" | ", falhas));
        if (alteradas == 0 && falhas.Count == 0 && !desativar)
        {
            return NetworkActionResult.Ok("O algoritmo de Nagle já estava no padrão do Windows.");
        }
        if (alteradas == 0)
        {
            return NetworkActionResult.Fail(
                "Nenhuma interface pôde ser alterada.",
                falhas.Count == 0 ? "Nenhuma interface com IP configurado." : "O Windows recusou a gravação no Registro.");
        }

        var mensagem = desativar
            ? $"Algoritmo de Nagle desativado em {alteradas} interface(s)."
            : $"Algoritmo de Nagle devolvido ao padrão em {alteradas} interface(s).";
        return falhas.Count == 0
            ? NetworkActionResult.Ok(mensagem)
            : NetworkActionResult.Ok(mensagem + $" {falhas.Count} interface(s) foram ignoradas.");
    });

    private static bool TemValoresNagle(string caminho) =>
        RegistryService.ValueExists(Registry.LocalMachine, caminho, "TcpAckFrequency")
        || RegistryService.ValueExists(Registry.LocalMachine, caminho, "TCPNoDelay");

    // -------------------------------------------------------------- Auto-Tuning

    /// <summary>Coloca o Receive Window Auto-Tuning em <c>normal</c>, o valor padrão recomendado.</summary>
    public Task<NetworkActionResult> SetTcpAutoTuningAsync() => SetTcpAutoTuningAsync("normal");

    /// <summary>Volta o Auto-Tuning para <c>disabled</c>.</summary>
    public Task<NetworkActionResult> RestoreTcpAutoTuningAsync() => SetTcpAutoTuningAsync("disabled");

    /// <summary>Define o nível de Auto-Tuning: <c>normal</c>, <c>disabled</c>, <c>experimental</c>, <c>highlyrestricted</c> ou <c>restricted</c>.</summary>
    public async Task<NetworkActionResult> SetTcpAutoTuningAsync(string level)
    {
        var permitidos = new[] { "normal", "disabled", "experimental", "highlyrestricted", "restricted" };
        var nivel = (level ?? string.Empty).Trim().ToLowerInvariant();
        if (!permitidos.Contains(nivel))
        {
            return NetworkActionResult.Fail($"Nível de Auto-Tuning inválido: {level}. Use {string.Join(", ", permitidos)}.");
        }
        return await ExecutarAsync("netsh.exe", $"int tcp set global autotuninglevel={nivel}", $"Auto-Tuning em {nivel}", "O Windows não mudou o ajuste automático da janela TCP.").ConfigureAwait(false);
    }

    // ------------------------------------------------------- Bandwidth Throttle

    public Task<NetworkActionResult> ApplyBandwidthThrottlingAsync() => AjustarThrottlingAsync(desativar: true);

    public Task<NetworkActionResult> RestoreBandwidthThrottlingAsync() => AjustarThrottlingAsync(desativar: false);

    private static Task<NetworkActionResult> AjustarThrottlingAsync(bool desativar) => Task.Run(() =>
    {
        try
        {
            ProcessRunner.EnsureAdministrator();
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Limitador de rede sem privilégio de administrador", exception.Message);
            return NetworkActionResult.Fail("Este ajuste precisa do Aetheris aberto como administrador.");
        }

        // 0xFFFFFFFF desativa o limitador; 10 (0x0A) é o padrão do Windows.
        var valor = desativar ? unchecked((int)0xFFFFFFFF) : 10;
        var resultado = RegistryService.SetDword(Registry.LocalMachine, MultimediaProfile, "NetworkThrottlingIndex", valor);
        if (!resultado.Success)
        {
            AppLogger.Warning("O Windows recusou a gravação do limitador de rede", resultado.Message);
            return NetworkActionResult.Fail("O Windows não gravou o limite de rede durante áudio e vídeo.");
        }

        return NetworkActionResult.Ok(desativar
            ? "O limite de rede durante áudio e vídeo foi desligado. O efeito completo vem depois de reiniciar."
            : "O limite de rede durante áudio e vídeo voltou ao padrão do Windows.");
    });

    // ----------------------------------------------------------- Ajustes avançados

    /// <summary>Consulta somente leitura do estado efetivo dos cinco ajustes avançados.</summary>
    public async Task<NetworkAdvancedState> ReadAdvancedStateAsync(CancellationToken cancellationToken = default)
    {
        var taskOffloadTask = ProcessRunner.RunCommandAsync("netsh.exe", "int ip show global", elevated: false, timeoutMs: 8000);
        var tcpGlobalTask = ProcessRunner.RunCommandAsync("netsh.exe", "int tcp show global", elevated: false, timeoutMs: 8000);
        var heuristicsTask = ProcessRunner.RunCommandAsync("netsh.exe", "int tcp show heuristics", elevated: false, timeoutMs: 8000);
        var powerTask = ReadNicPowerSavingDisabledAsync();
        var buffersTask = ReadBuffersMaximizedAsync();
        await Task.WhenAll(taskOffloadTask, tcpGlobalTask, heuristicsTask, powerTask, buffersTask).WaitAsync(TimeSpan.FromSeconds(12), cancellationToken).ConfigureAwait(false);

        var taskText = taskOffloadTask.Result.Output + taskOffloadTask.Result.Error;
        var tcpText = tcpGlobalTask.Result.Output + tcpGlobalTask.Result.Error;
        var heuristicText = heuristicsTask.Result.Output + heuristicsTask.Result.Error;
        var taskDisabled = MatchState(taskText, new[] { "task offload", "descarregamento de tarefa" }, expectedEnabled: false);
        var rscDisabled = MatchState(tcpText, new[] { "receive-side coalescing", "rsc", "coalesc" }, expectedEnabled: false);
        var rssEnabled = MatchState(tcpText, new[] { "receive-side scaling", "rss", "escala" }, expectedEnabled: true);
        var heuristicsDisabled = MatchState(heuristicText, new[] { "heuristic", "heurística", "heuristica" }, expectedEnabled: false);
        return new NetworkAdvancedState(taskDisabled, powerTask.Result, buffersTask.Result, rscDisabled, rssEnabled && heuristicsDisabled);
    }

    private static bool MatchState(string output, string[] labels, bool expectedEnabled)
    {
        foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.IndexOf(':');
            if (separator <= 0 || !labels.Any(label => line.Contains(label, StringComparison.OrdinalIgnoreCase))) continue;
            var value = line[(separator + 1)..].Trim();
            var enabled = value.StartsWith("enabled", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("habilitado", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("ativado", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("automatic", StringComparison.OrdinalIgnoreCase);
            return enabled == expectedEnabled;
        }
        return false;
    }

    private async Task<bool> ReadNicPowerSavingDisabledAsync()
    {
        const string script = "$items=@(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object Status -eq 'Up' | Get-NetAdapterPowerManagement -ErrorAction SilentlyContinue); if($items.Count -eq 0){ 'UNKNOWN'; exit 0 }; $ok=$true; foreach($item in $items){ $value=[string]$item.AllowComputerToTurnOffDevice; if($value -notmatch 'Disabled|Desabilitado|False'){ $ok=$false } }; if($ok){'TRUE'}else{'FALSE'}";
        var result = await ProcessRunner.RunPowerShellAsync(script, elevated: false, timeoutMs: 10000).ConfigureAwait(false);
        return result.Success && result.Output.Contains("TRUE", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> ReadBuffersMaximizedAsync()
    {
        if (!File.Exists(BufferBackupPath)) return false;
        try
        {
            var saved = DeserializeBufferBackups(await File.ReadAllTextAsync(BufferBackupPath).ConfigureAwait(false));
            if (saved.Count == 0) return false;
            var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(saved)));
            var script = $"$items=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{payload}')) | ConvertFrom-Json; $ok=$true; foreach($item in @($items)) {{ $p=Get-NetAdapterAdvancedProperty -Name $item.Name -RegistryKeyword $item.Keyword -ErrorAction SilentlyContinue; if($null -eq $p -or [string]$p.RegistryValue -ne [string]$item.NewValue) {{$ok=$false}} }}; if($ok){{'TRUE'}}else{{'FALSE'}}";
            var result = await ProcessRunner.RunPowerShellAsync(script, elevated: false, timeoutMs: 10000).ConfigureAwait(false);
            return result.Success && result.Output.Contains("TRUE", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public Task<NetworkActionResult> SetTaskOffloadAsync(bool disable) =>
        ExecutarAsync("netsh.exe", $"int ip set global taskoffload={(disable ? "disabled" : "enabled")}", disable ? "Task Offloading desabilitado" : "Task Offloading habilitado",
            "O Windows não mudou o descarregamento de tarefas da placa de rede.");

    public Task<NetworkActionResult> SetRscAsync(bool disable) =>
        ExecutarAsync("netsh.exe", $"int tcp set global rsc={(disable ? "disabled" : "enabled")}", disable ? "RSC desabilitado" : "RSC habilitado",
            "O Windows não mudou a junção de pacotes recebidos.");

    public Task<NetworkActionResult> SetRssAsync(bool enable) =>
        ExecutarAsync("netsh.exe", $"int tcp set global rss={(enable ? "enabled" : "disabled")}", enable ? "RSS habilitado" : "RSS desabilitado",
            "O Windows não mudou a divisão dos pacotes recebidos entre os núcleos.");

    public Task<NetworkActionResult> SetTcpHeuristicsAsync(bool disable) =>
        ExecutarAsync("netsh.exe", $"int tcp set heuristics {(disable ? "disabled" : "enabled")}", disable ? "Heurísticas TCP desabilitadas" : "Heurísticas TCP habilitadas",
            "O Windows não mudou as heurísticas de TCP.");

    public async Task<NetworkActionResult> TuneNetworkBuffersAsync(bool restore)
    {
        if (restore)
        {
            if (!File.Exists(BufferBackupPath)) return NetworkActionResult.Fail("Nenhum backup de buffers de rede foi encontrado.");
            try
            {
                var saved = DeserializeBufferBackups(await File.ReadAllTextAsync(BufferBackupPath).ConfigureAwait(false));
                if (saved.Count == 0) return NetworkActionResult.Fail("O backup de buffers está vazio.");
                var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(saved)));
                var script = $"$items=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{payload}')) | ConvertFrom-Json; foreach($item in @($items)) {{ Set-NetAdapterAdvancedProperty -Name $item.Name -RegistryKeyword $item.Keyword -RegistryValue $item.Original -NoRestart -Confirm:$false }}";
                var result = await ProcessRunner.RunPowerShellAsync(script, elevated: true, timeoutMs: 60000).ConfigureAwait(false);
                if (!result.Success) return NetworkActionResult.Fail("Não foi possível restaurar os buffers da NIC.", Detalhar(result));
                File.Delete(BufferBackupPath);
                return NetworkActionResult.Ok($"Buffers restaurados em {saved.Count} propriedade(s) de adaptador.");
            }
            catch (Exception exception) { return NetworkActionResult.Fail("Falha ao restaurar os buffers da NIC.", exception.Message); }
        }

        const string queryScript = "$items=@(); Get-NetAdapter -Physical | Where-Object Status -eq 'Up' | ForEach-Object { $adapter=$_.Name; foreach($keyword in @('*ReceiveBuffers','*TransmitBuffers')) { $p=Get-NetAdapterAdvancedProperty -Name $adapter -RegistryKeyword $keyword -ErrorAction SilentlyContinue; if($null -ne $p) { $values=@($p.ValidRegistryValues | ForEach-Object { $number=0; if([int]::TryParse([string]$_,[ref]$number)){ $number } }); if($values.Count -gt 0) { $max=($values | Measure-Object -Maximum).Maximum; $items += [pscustomobject]@{Name=$adapter;Keyword=$keyword;Original=[string]$p.RegistryValue;NewValue=[string]$max} } } } }; $items | ConvertTo-Json -Compress";
        var query = await ProcessRunner.RunPowerShellAsync(queryScript, elevated: true, timeoutMs: 60000).ConfigureAwait(false);
        if (!query.Success || string.IsNullOrWhiteSpace(query.Output)) return NetworkActionResult.Fail("O driver não expôs buffers ajustáveis na NIC ativa.", Detalhar(query));

        try
        {
            var discovered = DeserializeBufferBackups(query.Output.Trim());
            if (discovered.Count == 0) return NetworkActionResult.Fail("O driver não expôs valores numéricos de Receive/Transmit Buffers.");
            var folder = Path.GetDirectoryName(BufferBackupPath)!;
            Directory.CreateDirectory(folder);
            var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(discovered)));
            var applyScript = $"$items=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{payload}')) | ConvertFrom-Json; foreach($item in @($items)) {{ Set-NetAdapterAdvancedProperty -Name $item.Name -RegistryKeyword $item.Keyword -RegistryValue $item.NewValue -NoRestart -Confirm:$false }}";
            var applied = await ProcessRunner.RunPowerShellAsync(applyScript, elevated: true, timeoutMs: 60000).ConfigureAwait(false);
            if (!applied.Success) return NetworkActionResult.Fail("O Windows recusou o ajuste de buffers; nenhum backup foi mantido como aplicado.", Detalhar(applied));
            await File.WriteAllTextAsync(BufferBackupPath, JsonSerializer.Serialize(discovered, new JsonSerializerOptions { WriteIndented = true })).ConfigureAwait(false);
            return NetworkActionResult.Ok($"Buffers Receive/Transmit ajustados ao maior valor exposto pelo driver em {discovered.Count} propriedade(s).", "Pode exigir reinicialização do adaptador.");
        }
        catch (Exception exception) { return NetworkActionResult.Fail("A resposta do driver para os buffers não pôde ser interpretada.", exception.Message); }
    }

    public async Task<NetworkActionResult> SetNicPowerSavingAsync(bool disable)
    {
        var verb = disable ? "Disable-NetAdapterPowerManagement" : "Enable-NetAdapterPowerManagement";
        var script = $"Get-NetAdapter -Physical | Where-Object Status -eq 'Up' | {verb} -NoRestart -Confirm:$false";
        var result = await ProcessRunner.RunPowerShellAsync(script, elevated: true, timeoutMs: 60000).ConfigureAwait(false);
        return result.Success
            ? NetworkActionResult.Ok(disable ? "Economia de energia dos adaptadores ativos desabilitada." : "Economia de energia dos adaptadores ativos habilitada.", Detalhar(result))
            : NetworkActionResult.Fail(disable ? "Não foi possível desabilitar a economia de energia do adaptador." : "Não foi possível habilitar a economia de energia do adaptador.", Detalhar(result));
    }

    private static List<NetworkBufferBackup> DeserializeBufferBackups(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind == JsonValueKind.Array)
            return JsonSerializer.Deserialize<List<NetworkBufferBackup>>(json) ?? new List<NetworkBufferBackup>();
        if (document.RootElement.ValueKind == JsonValueKind.Object)
        {
            var item = JsonSerializer.Deserialize<NetworkBufferBackup>(json);
            return item is null ? new List<NetworkBufferBackup>() : new List<NetworkBufferBackup> { item };
        }
        return new List<NetworkBufferBackup>();
    }

    // ----------------------------------------------------------------------- ECN

    public Task<NetworkActionResult> EnableEcnAsync() => ExecutarAsync("netsh.exe", "int tcp set global ecncapability=enabled", "ECN habilitado", "O Windows não ligou o ECN.");

    public Task<NetworkActionResult> EnableEcnDefaultAsync() => ExecutarAsync("netsh.exe", "int tcp set global ecncapability=disabled", "ECN desabilitado", "O Windows não desligou o ECN.");

    // ------------------------------------------------------------------ diversos

    public async Task<NetworkActionResult> ResetTcpStackAsync()
    {
        var winsock = await ExecutarAsync("netsh.exe", "winsock reset", "Winsock resetado", "O Windows não redefiniu o Winsock.").ConfigureAwait(false);
        if (!winsock.Success) return winsock;
        var ip = await ExecutarAsync("netsh.exe", "int ip reset", "Pilha IP resetada", "O Windows não redefiniu o TCP/IP.").ConfigureAwait(false);
        return ip.Success
            ? NetworkActionResult.Ok("Winsock e TCP/IP redefinidos. Reinicie o computador para concluir.")
            : ip;
    }

    public async Task<NetworkActionResult> RestartAdaptersAsync()
    {
        const string script = "Get-NetAdapter -Physical | Where-Object Status -eq 'Up' | Restart-NetAdapter -Confirm:$false";
        var resultado = await ProcessRunner.RunPowerShellAsync(script, elevated: true, timeoutMs: 60000).ConfigureAwait(false);
        return resultado.Started && resultado.ExitCode == 0
            ? NetworkActionResult.Ok("Os adaptadores físicos ativos foram reiniciados.")
            : NetworkActionResult.Fail("Não foi possível reiniciar os adaptadores.", Detalhar(resultado));
    }

    public Task<PingSummary> PingAsync(string? host, int tentativas = 4) => Task.Run(() =>
    {
        var destino = string.IsNullOrWhiteSpace(host) ? "1.1.1.1" : host.Trim();
        var tempos = new List<long>(tentativas);

        using var ping = new Ping();
        for (var i = 0; i < tentativas; i++)
        {
            try
            {
                var resposta = ping.Send(destino, 2000);
                if (resposta?.Status == IPStatus.Success) tempos.Add(resposta.RoundtripTime);
            }
            catch { /* host inválido ou sem rota: conta como perda */ }
        }

        return tempos.Count == 0
            ? new PingSummary(destino, tentativas, 0, 0, 0, 0)
            : new PingSummary(destino, tentativas, tempos.Count, tempos.Average(), tempos.Min(), tempos.Max());
    });

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Executa um comando elevado e converte o resultado em <see cref="NetworkActionResult"/>,
    /// mantendo a saída técnica fora da UI quando o PowerShell devolve CLIXML. Numa falha a
    /// mensagem é <paramref name="falha"/>; o comando e o código de saída vão só para o registro.
    /// </summary>
    private static async Task<NetworkActionResult> ExecutarAsync(string arquivo, string argumentos, string descricao, string falha)
    {
        var resultado = await ProcessRunner.RunCommandAsync(arquivo, argumentos, elevated: true, timeoutMs: 30000).ConfigureAwait(false);
        if (resultado.Success) return NetworkActionResult.Ok($"{descricao} aplicado com sucesso.", Detalhar(resultado));

        AppLogger.Warning("Comando de rede recusado", new
        {
            comando = $"{arquivo} {argumentos}",
            iniciou = resultado.Started,
            tempoEsgotado = resultado.TimedOut,
            codigo = resultado.ExitCode
        });
        return NetworkActionResult.Fail(falha, resultado.TimedOut ? "O Windows não respondeu a tempo." : Detalhar(resultado));
    }

    private static string Detalhar(ProcessRunResult resultado)
    {
        var bruto = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(resultado.Failure)) bruto.Append(resultado.Failure).Append(' ');
        if (!string.IsNullOrWhiteSpace(resultado.Error)) bruto.Append(resultado.Error.Trim()).Append(' ');
        if (!string.IsNullOrWhiteSpace(resultado.Output)) bruto.Append(resultado.Output.Trim());
        var texto = bruto.ToString().Trim();
        if (texto.Length == 0) return string.Empty;

        if (Regex.IsMatch(texto, @"CLIXML|<(?:(?:Objs|S|Obj|MS|PR|TN|TS|I|B|D|Nil|Property)\b)", RegexOptions.IgnoreCase))
        {
            Trace.WriteLine($"[dlrow] NetworkService diagnóstico PowerShell bruto: {texto}");
            var linhasLegiveis = texto.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(linha => linha.Trim())
                .Where(linha => linha.Length > 0
                    && !linha.StartsWith("#<", StringComparison.OrdinalIgnoreCase)
                    && !linha.StartsWith("<", StringComparison.Ordinal)
                    && !linha.Contains("CLIXML", StringComparison.OrdinalIgnoreCase))
                .Select(linha => Regex.Replace(linha, @"<[^>]+>", " ").Trim())
                .Where(linha => linha.Length > 0 && !linha.Contains(" Version=", StringComparison.OrdinalIgnoreCase))
                .ToList();
            return linhasLegiveis.Count == 0
                ? "O Windows devolveu um diagnóstico técnico sem mensagem legível. Consulte o detalhe no log do aplicativo."
                : string.Join(" ", linhasLegiveis);
        }

        return texto.Length > 420 ? texto[..420] + "…" : texto;
    }
}
