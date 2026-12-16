using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace DlrowOptimizer;

/// <summary>
/// Rede: o DNS do adaptador ativo, os ajustes de TCP/IP (que esperam o botão de aplicar),
/// o teste de conexão e as ferramentas do Windows que derrubam a conexão por um instante.
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan NetworkReadTimeout = TimeSpan.FromSeconds(6);

    private NetworkState? _networkState;

    private string? _networkReadError;

    private int _networkReadVersion;

    private int _networkReadsInFlight;

    /// <summary>Uma ação de DNS ou de ferramenta em curso; só uma mexe na rede por vez.</summary>
    private bool _networkActionRunning;

    private bool _networkPingRunning;

    private PendingPage? _networkTcpSwitches;

    private PendingSwitches? _networkSwitches;

    private PendingPage NetworkTcpSwitches => _networkTcpSwitches ??= new("TCP/IP", new[]
    {
        NetworkRow(TcpNagleToggle, TcpNagleState, () => _networkState?.NagleDisabled == true, _networkService.ApplyNagleAsync, _networkService.RestoreNagleAsync),
        NetworkRow(TcpAutoTuneToggle, TcpAutoTuneState, () => _networkState?.AutoTuningNormal == true, _networkService.SetTcpAutoTuningAsync, _networkService.RestoreTcpAutoTuningAsync),
        NetworkRow(TcpThrottleToggle, TcpThrottleState, () => _networkState?.BandwidthThrottlingDisabled == true, _networkService.ApplyBandwidthThrottlingAsync, _networkService.RestoreBandwidthThrottlingAsync),
        NetworkRow(TcpEcnToggle, TcpEcnState, () => _networkState?.EcnEnabled == true, _networkService.EnableEcnAsync, _networkService.EnableEcnDefaultAsync)
    }, NetworkSummaryText, NetworkSummaryDetail, ApplyNetworkTcpButton);

    private PendingSwitches NetworkSwitches => _networkSwitches ??= new(
        this, ReadNetworkStateAsync, () => _networkState is not null, () => _networkReadError, NetworkTcpSwitches);

    private static PendingRow NetworkRow(
        ToggleButton toggle,
        TextBlock state,
        Func<bool> isApplied,
        Func<Task<NetworkActionResult>> turnOn,
        Func<Task<NetworkActionResult>> turnOff) =>
        new(toggle, state, isApplied, async enable =>
        {
            var result = await (enable ? turnOn() : turnOff());
            return (result.Success, DescribeNetworkResult(result));
        });

    // ------------------------------------------------------------------ leitura

    /// <summary>Relê TCP/IP e DNS e alinha a tela; o que ainda não foi aplicado continua como o usuário deixou.</summary>
    private async Task RefreshNetworkStateAsync()
    {
        if (!IsLoaded) return;
        _networkReadsInFlight++;
        UpdateNetworkControls();
        try
        {
            await NetworkSwitches.RefreshAsync();
        }
        finally
        {
            _networkReadsInFlight--;
            ShowDnsState();
        }
    }

    /// <summary>
    /// Lê TCP/IP e DNS sem lançar. Quando duas leituras se cruzam, vale a que começou por
    /// último; o resultado da anterior é descartado.
    /// </summary>
    private async Task ReadNetworkStateAsync()
    {
        var version = ++_networkReadVersion;
        try
        {
            var state = await _networkService.ReadStateAsync().WaitAsync(NetworkReadTimeout);
            if (version != _networkReadVersion) return;
            _networkState = state;
            _networkReadError = null;
        }
        catch (TimeoutException)
        {
            if (version == _networkReadVersion)
                _networkReadError = $"O Windows não respondeu em {NetworkReadTimeout.TotalSeconds:0} segundos. Atualize para tentar de novo.";
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Falha ao ler o estado da rede", exception.Message);
            if (version == _networkReadVersion) _networkReadError = exception.Message;
        }
    }

    private void ShowDnsState()
    {
        DnsStateText.Text = DescribeDns();
        UpdateNetworkControls();
    }

    private string DescribeDns()
    {
        if (_networkState is null)
            return _networkReadError is null ? "Lendo o adaptador ativo" : "O servidor em uso não foi lido.";

        var dns = _networkState.Dns;
        if (dns.Adapter is null) return "Nenhum adaptador de rede ativo.";
        if (dns.Servers.Count == 0) return $"{dns.Adapter} não tem servidor DNS IPv4.";

        var servers = JoinWithAnd(dns.Servers);
        var named = dns.Profile is null ? servers : $"{dns.Profile.Name} ({servers})";
        var origin = dns.Manual switch
        {
            true => ", definido manualmente",
            false => ", recebido automaticamente",
            null => string.Empty
        };
        return $"Em uso em {dns.Adapter}: {named}{origin}.";
    }

    /// <summary>O indicador de trabalho e quais botões fazem sentido agora.</summary>
    private void UpdateNetworkControls()
    {
        var busy = _networkActionRunning || NetworkSwitches.Applying;
        NetworkLoadingSpinner.Visibility = _networkReadsInFlight > 0 || _networkActionRunning
            ? Visibility.Visible
            : Visibility.Collapsed;

        var dns = _networkState?.Dns;
        var selected = DnsProfileCombo.SelectedItem as DnsProfile;
        // Regravar o perfil que já está no adaptador não muda nada.
        var alreadyInUse = dns is { Manual: true, Profile: not null } && dns.Profile == selected;
        ApplyDnsButton.IsEnabled = !busy && selected is not null && !alreadyInUse;
        RestoreDnsButton.IsEnabled = !busy && dns?.Manual != false;
        FlushDnsButton.IsEnabled = !busy;
        RestartAdaptersButton.IsEnabled = !busy;
        ResetTcpStackButton.IsEnabled = !busy;
    }

    private void DnsProfileCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) UpdateNetworkControls();
    }

    private async void RefreshNetwork_Click(object sender, RoutedEventArgs e)
    {
        await RefreshNetworkStateAsync();
        SetStatus(_networkReadError is null ? "Estado da rede lido de novo" : "O estado da rede não foi lido");
    }

    // ------------------------------------------------------------------- TCP/IP

    private void NetworkToggle_Changed(object sender, RoutedEventArgs e) => NetworkSwitches.ToggleChanged(sender);

    private async void ApplyNetworkTcp_Click(object sender, RoutedEventArgs e)
    {
        if (_networkActionRunning) return;
        var applying = NetworkSwitches.ApplyAsync(NetworkTcpSwitches);
        UpdateNetworkControls();
        await applying;
        ShowDnsState();
    }

    // ------------------------------------------------------------ DNS e ferramentas

    private async void ApplyDns_Click(object sender, RoutedEventArgs e)
    {
        if (DnsProfileCombo.SelectedItem is not DnsProfile profile) return;
        await RunNetworkActionAsync($"Gravando o DNS {profile.Name}", () => _networkService.ApplyDnsAsync(profile),
            state => state.Dns.Profile == profile, $"A leitura da rede não mostra o DNS {profile.Name} em uso.");
    }

    private async void RestoreDns_Click(object sender, RoutedEventArgs e) =>
        await RunNetworkActionAsync("Voltando ao DNS automático", _networkService.RestoreDhcpAsync,
            state => state.Dns.Manual == false, "A leitura da rede ainda mostra um DNS definido manualmente.");

    private async void FlushDns_Click(object sender, RoutedEventArgs e) =>
        await RunNetworkActionAsync("Limpando o cache de nomes", _networkService.FlushDnsAsync);

    private async void RestartNetworkAdapters_Click(object sender, RoutedEventArgs e)
    {
        var confirmed = CleanConfirmationDialog.Confirm(
            this,
            "Reiniciar os adaptadores de rede?",
            "Os adaptadores físicos ligados são desligados e religados. A conexão cai por alguns segundos, e downloads e partidas em andamento são interrompidos.",
            "Reiniciar");
        if (confirmed) await RunNetworkActionAsync("Reiniciando os adaptadores de rede", _networkService.RestartAdaptersAsync);
    }

    private async void ResetTcpStack_Click(object sender, RoutedEventArgs e)
    {
        var confirmed = CleanConfirmationDialog.Confirm(
            this,
            "Redefinir Winsock e TCP/IP?",
            "O Windows reescreve as configurações de TCP/IP e de DHCP, como se o protocolo fosse reinstalado. Endereço IP fixo e DNS manual podem voltar ao automático, e é preciso reiniciar o computador para concluir.",
            "Redefinir");
        if (confirmed) await RunNetworkActionAsync("Redefinindo Winsock e TCP/IP", _networkService.ResetTcpStackAsync);
    }

    /// <summary>
    /// Executa uma ação que mexe na rede, relê o estado e conta o resultado. Com
    /// <paramref name="confirms"/>, um sucesso só é anunciado se a releitura da tela concordar.
    /// </summary>
    private async Task RunNetworkActionAsync(
        string activity,
        Func<Task<NetworkActionResult>> action,
        Func<NetworkState, bool>? confirms = null,
        string notConfirmed = "")
    {
        if (_networkActionRunning || NetworkSwitches.Applying) return;
        _networkActionRunning = true;
        UpdateNetworkControls();
        SetStatus(activity);

        NetworkActionResult result;
        try
        {
            result = await action();
        }
        catch (Exception exception)
        {
            AppLogger.Error($"Falha em uma ação de rede ({activity}).", exception);
            result = NetworkActionResult.Fail("A ação não foi concluída.", exception.Message);
        }
        finally
        {
            _networkActionRunning = false;
        }

        await RefreshNetworkStateAsync();
        if (result.Success && confirms is not null && _networkReadError is null && _networkState is { } state && !confirms(state))
            result = NetworkActionResult.Fail(notConfirmed);
        var message = DescribeNetworkResult(result);
        Notify(message, !result.Success);
    }

    /// <summary>A recusa do Windows vem com o motivo; um sucesso dispensa o detalhe técnico.</summary>
    private static string DescribeNetworkResult(NetworkActionResult result) =>
        result.Success ? result.Message : JoinSentences(result.Message, result.Detail);

    // ---------------------------------------------------------- teste de conexão

    private async void PingNetwork_Click(object sender, RoutedEventArgs e) => await RunPingAsync();

    private async void NetworkPingHostBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await RunPingAsync();
    }

    private async Task RunPingAsync()
    {
        if (_networkPingRunning) return;
        _networkPingRunning = true;
        NetworkPingButton.IsEnabled = false;
        var host = NetworkPingHostBox.Text.Trim();
        NetworkPingResult.Text = host.Length == 0 ? "Testando 1.1.1.1" : $"Testando {host}";
        NetworkPingResult.Visibility = Visibility.Visible;
        try
        {
            var result = await _networkService.PingAsync(host);
            NetworkPingResult.Text = DescribePing(result);
            SetStatus(result.Received == 0 ? $"{result.Host} não respondeu ao teste" : $"Teste de conexão com {result.Host} concluído");
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Falha no teste de conexão", exception.Message);
            NetworkPingResult.Text = $"O teste não foi concluído: {exception.Message}";
        }
        finally
        {
            _networkPingRunning = false;
            NetworkPingButton.IsEnabled = true;
        }

        // O resultado aparece longe do botão que o pediu: quem usa leitor de tela é avisado da mudança.
        UIElementAutomationPeer.FromElement(NetworkPingResult)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static string DescribePing(PingSummary result)
    {
        if (result.Received == 0)
            return $"{result.Host} não respondeu a nenhum dos {result.Sent} envios.";

        var time = result.MinMs == result.MaxMs
            ? DisplayCulture.Format($"{result.Host} respondeu em {result.AverageMs:0} ms")
            : DisplayCulture.Format($"{result.Host} respondeu em {result.AverageMs:0} ms em média, entre {result.MinMs} e {result.MaxMs} ms");
        var loss = result.Lost switch
        {
            0 => $"Nenhuma perda em {result.Sent} envios.",
            1 => $"1 de {result.Sent} envios ficou sem resposta.",
            _ => $"{result.Lost} de {result.Sent} envios ficaram sem resposta."
        };
        return $"{time}. {loss}";
    }

    private static string JoinWithAnd(IReadOnlyList<string> items) => items.Count switch
    {
        0 => string.Empty,
        1 => items[0],
        _ => $"{string.Join(", ", items.Take(items.Count - 1))} e {items[^1]}"
    };
}
