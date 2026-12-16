using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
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

        var global = await ProcessRunner.RunCommandAsync("netsh.exe", "int tcp show global", elevated: false, timeoutMs: 8000).ConfigureAwait(false);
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
            throw new InvalidOperationException("O netsh não informou o ajuste automático da janela nem o ECN.");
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

    private static bool LerNagleDesativado()
    {
        foreach (var nome in RegistryService.EnumerateSubKeyNames(Registry.LocalMachine, TcpipInterfaces))
        {
            var caminho = $@"{TcpipInterfaces}\{nome}";
            if (RegistryService.ReadDword(Registry.LocalMachine, caminho, "TcpAckFrequency") == 1
                && RegistryService.ReadDword(Registry.LocalMachine, caminho, "TCPNoDelay") == 1)
            {
                return true;
            }
        }
        return false;
    }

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

    /// <summary>
    /// O adaptador que leva o tráfego para fora. Com Hyper-V, WSL ou uma VPN instalados há
    /// vários adaptadores ligados ao mesmo tempo; o que tem gateway IPv4 é o da conexão real.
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
            return ligados.FirstOrDefault(TemGatewayIpv4) ?? ligados.FirstOrDefault();
        }
        catch { return null; }
    }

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

    public async Task<NetworkActionResult> ApplyDnsAsync(DnsProfile profile)
    {
        var adaptador = AdaptadorAtivo()?.Name;
        if (adaptador is null) return NetworkActionResult.Fail("Nenhum adaptador de rede ativo foi encontrado.");

        var primeiro = await ExecutarAsync("netsh.exe", $"interface ip set dns name=\"{adaptador}\" static {profile.Primary} primary", $"DNS primário {profile.Primary}").ConfigureAwait(false);
        if (!primeiro.Success) return primeiro;

        var segundo = await ExecutarAsync("netsh.exe", $"interface ip add dns name=\"{adaptador}\" {profile.Secondary} index=2", $"DNS secundário {profile.Secondary}").ConfigureAwait(false);
        if (!segundo.Success) return segundo;

        await ProcessRunner.RunCommandAsync("ipconfig.exe", "/flushdns", elevated: false, timeoutMs: 15000).ConfigureAwait(false);
        return NetworkActionResult.Ok($"{adaptador} passou a usar o DNS {profile.Name}: {profile.Primary} e {profile.Secondary}.");
    }

    public async Task<NetworkActionResult> RestoreDhcpAsync()
    {
        var adaptador = AdaptadorAtivo()?.Name;
        if (adaptador is null) return NetworkActionResult.Fail("Nenhum adaptador de rede ativo foi encontrado.");

        var resultado = await ExecutarAsync("netsh.exe", $"interface ip set dns name=\"{adaptador}\" dhcp", "DNS automático").ConfigureAwait(false);
        if (!resultado.Success) return resultado;

        await ProcessRunner.RunCommandAsync("ipconfig.exe", "/flushdns", elevated: false, timeoutMs: 15000).ConfigureAwait(false);
        return NetworkActionResult.Ok($"{adaptador} voltou a usar o DNS informado pela rede.");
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
            return NetworkActionResult.Fail("Nagle exige privilégio de administrador.", exception.Message);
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

            // Só toca em interfaces com endereço configurado, para não poluir GUIDs órfãos.
            var temIp = RegistryService.ReadValue(Registry.LocalMachine, caminho, "DhcpIPAddress") is not null
                        || RegistryService.ReadValue(Registry.LocalMachine, caminho, "IPAddress") is not null;
            if (!temIp) continue;

            var ack = desativar
                ? RegistryService.SetDword(Registry.LocalMachine, caminho, "TcpAckFrequency", 1)
                : RegistryService.DeleteValue(Registry.LocalMachine, caminho, "TcpAckFrequency");
            var delay = desativar
                ? RegistryService.SetDword(Registry.LocalMachine, caminho, "TCPNoDelay", 1)
                : RegistryService.DeleteValue(Registry.LocalMachine, caminho, "TCPNoDelay");

            if (ack.Success && delay.Success) alteradas++;
            else falhas.Add($"{nome}: {(ack.Success ? delay.Message : ack.Message)}");
        }

        if (alteradas == 0)
        {
            return NetworkActionResult.Fail(
                "Nenhuma interface pôde ser alterada.",
                falhas.Count == 0 ? "Nenhuma interface com IP configurado." : string.Join(" | ", falhas));
        }

        var mensagem = desativar
            ? $"Nagle e TCP ACK delay desativados em {alteradas} interface(s)."
            : $"Nagle e TCP ACK delay devolvidos ao padrão em {alteradas} interface(s).";
        return falhas.Count == 0
            ? NetworkActionResult.Ok(mensagem)
            : NetworkActionResult.Ok(mensagem + $" {falhas.Count} interface(s) foram ignoradas.", string.Join(" | ", falhas));
    });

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
        return await ExecutarAsync("netsh.exe", $"int tcp set global autotuninglevel={nivel}", $"Auto-Tuning em {nivel}").ConfigureAwait(false);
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
            return NetworkActionResult.Fail("Bandwidth Throttling exige privilégio de administrador.", exception.Message);
        }

        // 0xFFFFFFFF desativa o limitador; 10 (0x0A) é o padrão do Windows.
        var valor = desativar ? unchecked((int)0xFFFFFFFF) : 10;
        var resultado = RegistryService.SetDword(Registry.LocalMachine, MultimediaProfile, "NetworkThrottlingIndex", valor);
        if (!resultado.Success)
        {
            return NetworkActionResult.Fail("Não foi possível gravar NetworkThrottlingIndex.", resultado.Message);
        }

        return NetworkActionResult.Ok(desativar
            ? "Bandwidth Throttling desativado (NetworkThrottlingIndex = 0xFFFFFFFF). Efeito completo após reiniciar."
            : "Bandwidth Throttling devolvido ao padrão do Windows (NetworkThrottlingIndex = 10).");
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
        ExecutarAsync("netsh.exe", $"int ip set global taskoffload={(disable ? "disabled" : "enabled")}", disable ? "Task Offloading desabilitado" : "Task Offloading habilitado");

    public Task<NetworkActionResult> SetRscAsync(bool disable) =>
        ExecutarAsync("netsh.exe", $"int tcp set global rsc={(disable ? "disabled" : "enabled")}", disable ? "RSC desabilitado" : "RSC habilitado");

    public Task<NetworkActionResult> SetRssAsync(bool enable) =>
        ExecutarAsync("netsh.exe", $"int tcp set global rss={(enable ? "enabled" : "disabled")}", enable ? "RSS habilitado" : "RSS desabilitado");

    public Task<NetworkActionResult> SetTcpHeuristicsAsync(bool disable) =>
        ExecutarAsync("netsh.exe", $"int tcp set heuristics {(disable ? "disabled" : "enabled")}", disable ? "Heurísticas TCP desabilitadas" : "Heurísticas TCP habilitadas");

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

    public Task<NetworkActionResult> EnableEcnAsync() => ExecutarAsync("netsh.exe", "int tcp set global ecncapability=enabled", "ECN habilitado");

    public Task<NetworkActionResult> EnableEcnDefaultAsync() => ExecutarAsync("netsh.exe", "int tcp set global ecncapability=disabled", "ECN desabilitado");

    // ------------------------------------------------------------------ diversos

    public async Task<NetworkActionResult> ResetTcpStackAsync()
    {
        var winsock = await ExecutarAsync("netsh.exe", "winsock reset", "Winsock resetado").ConfigureAwait(false);
        if (!winsock.Success) return winsock;
        var ip = await ExecutarAsync("netsh.exe", "int ip reset", "Pilha IP resetada").ConfigureAwait(false);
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
    /// mantendo a saída técnica fora da UI quando o PowerShell devolve CLIXML.
    /// </summary>
    private static async Task<NetworkActionResult> ExecutarAsync(string arquivo, string argumentos, string descricao)
    {
        var resultado = await ProcessRunner.RunCommandAsync(arquivo, argumentos, elevated: true, timeoutMs: 30000).ConfigureAwait(false);

        if (!resultado.Started)
        {
            return NetworkActionResult.Fail($"{descricao}: não foi possível iniciar {arquivo}.", Detalhar(resultado));
        }
        if (resultado.TimedOut)
        {
            return NetworkActionResult.Fail($"{descricao}: o comando excedeu o tempo limite e foi encerrado.", Detalhar(resultado));
        }
        if (resultado.ExitCode != 0)
        {
            return NetworkActionResult.Fail($"{descricao}: {arquivo} retornou código {resultado.ExitCode}.", Detalhar(resultado));
        }
        return NetworkActionResult.Ok($"{descricao} aplicado com sucesso.", Detalhar(resultado));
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
