using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace DlrowOptimizer;

/// <summary>
/// Rede: DNS, flush, testes de ping/perda de pacotes e algoritmos Nagle/Auto-Tuning.
/// Parte de <see cref="MainWindow"/> extraída do monólito original de 2.841 linhas.
/// </summary>
public partial class MainWindow
{
    private NetworkState? _networkState;

    private bool _synchronizingNetworkUi;

    private async Task RefreshNetworkStateAsync()
    {
        if (!IsLoaded) return;
        try
        {
            NetworkLoadingSpinner.Visibility = Visibility.Visible;
            _synchronizingNetworkUi = true;
            _networkState = await _networkService.ReadStateAsync().WaitAsync(TimeSpan.FromSeconds(6));
            TcpNagleToggle.IsChecked = _networkState.NagleDisabled;
            TcpAutoTuneToggle.IsChecked = _networkState.AutoTuningNormal;
            TcpThrottleToggle.IsChecked = _networkState.BandwidthThrottlingDisabled;
            TcpEcnToggle.IsChecked = _networkState.EcnEnabled;
            SetNetworkTcpControlsEnabled(true);
            NetworkStateText.Text = $"Auto-Tuning: {(_networkState.AutoTuningNormal ? "normal" : "fora do padrão")} · ECN: {(_networkState.EcnEnabled ? "ativado" : "desativado/padrão")}";
            DnsStatusText.Text = $"DNS atual: {_networkState.DnsSummary}";
            NetworkTcpStatus.Text = _networkState.NagleDisabled ? "Nagle/TCP ACK desativado na interface ativa." : "Nagle/TCP ACK está no estado padrão.";
        }
        catch (TimeoutException)
        {
            _networkState = null;
            _synchronizingNetworkUi = true;
            TcpNagleToggle.IsChecked = null;
            TcpAutoTuneToggle.IsChecked = null;
            TcpThrottleToggle.IsChecked = null;
            TcpEcnToggle.IsChecked = null;
            SetNetworkTcpControlsEnabled(false);
            _synchronizingNetworkUi = false;
            NetworkStateText.Text = "Estado desconhecido · consulta excedeu o limite";
            DnsStatusText.Text = "Atualize o diagnóstico antes de aplicar ajustes TCP/IP.";
            NetworkTcpStatus.Text = "Nenhuma alteração TCP/IP pode ser aplicada enquanto o estado atual for desconhecido.";
        }
        catch (Exception exception)
        {
            _networkState = null;
            _synchronizingNetworkUi = true;
            TcpNagleToggle.IsChecked = null;
            TcpAutoTuneToggle.IsChecked = null;
            TcpThrottleToggle.IsChecked = null;
            TcpEcnToggle.IsChecked = null;
            SetNetworkTcpControlsEnabled(false);
            _synchronizingNetworkUi = false;
            NetworkStateText.Text = "Estado da rede indisponível";
            DnsStatusText.Text = exception.Message;
            NetworkTcpStatus.Text = "Atualize o diagnóstico antes de aplicar ajustes TCP/IP.";
        }
        finally
        {
            _synchronizingNetworkUi = false;
            NetworkLoadingSpinner.Visibility = Visibility.Collapsed;
            NetworkPage.IsEnabled = true;
        }
    }

    private void SetNetworkTcpControlsEnabled(bool enabled)
    {
        TcpNagleToggle.IsEnabled = enabled;
        TcpAutoTuneToggle.IsEnabled = enabled;
        TcpThrottleToggle.IsEnabled = enabled;
        TcpEcnToggle.IsEnabled = enabled;
        ApplyNetworkTcpButton.IsEnabled = enabled;
    }
    private void NetworkToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingNetworkUi || !IsLoaded) return;
        NetworkTcpStatus.Text = "Seleção alterada; confirme em Aplicar rede para executar.";
        SetStatus("Seleção de rede alterada");
    }

    private async void RefreshNetwork_Click(object sender, RoutedEventArgs e)
    {
        await RefreshNetworkStateAsync();
        SetStatus("Estado da rede consultado novamente");
    }

    private async Task<NetworkActionResult> ConfirmNetworkActionAsync(string message, Func<Task<NetworkActionResult>> action)
    {
        _toastManager.Show(message, true);
        SetBusy(true, "Executando ação de rede...");
        var result = await action();
        await RefreshNetworkStateAsync();
                SetBusy(false, result.Message);
        SetStatus(result.Message);
        _toastManager.Show(result.Message, !result.Success);
        return result;
    }

    private async void ApplyDns_Click(object sender, RoutedEventArgs e)
    {
        var profile = (DnsProfileCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Cloudflare";
        var result = await ConfirmNetworkActionAsync($"Aplicando o perfil DNS {profile} no adaptador IPv4 ativo. A conexão pode ser interrompida por alguns segundos.", () => _networkService.ApplyDnsAsync(profile));
        if (!result.Success) _toastManager.Show(result.Message, true);
    }

    private async void RestoreDns_Click(object sender, RoutedEventArgs e)
    {
        var result = await ConfirmNetworkActionAsync("Restaurando servidores DNS para DHCP.", _networkService.RestoreDhcpAsync);
        if (!result.Success) _toastManager.Show(result.Message, true);
    }

    private async void FlushDns_Click(object sender, RoutedEventArgs e)
    {
        var result = await ConfirmNetworkActionAsync("Limpar o cache DNS agora?", _networkService.FlushDnsAsync);
        if (result.Success)
        {
            LastActionText.Text = "Cache DNS atualizado";
            LastActionDetail.Text = result.Message;
        }
    }

    private async void ApplyNetworkTcp_Click(object sender, RoutedEventArgs e)
    {
                if (_networkState is null)
        {
            NetworkTcpStatus.Text = "Estado da rede desconhecido. Atualize o diagnóstico antes de aplicar ajustes.";
            _toastManager.Show("Estado da rede desconhecido; nenhuma alteração TCP/IP foi aplicada.", true);
            return;
        }
// Cada ação carrega um rótulo legível: quando o Windows recusa, o usuário
        // vê qual ajuste falhou e a mensagem exata do sistema — nunca um toggle
        // voltando sozinho e sem explicação.
        var actions = new List<(string Label, Func<Task<NetworkActionResult>> Run)>();

        if (TcpNagleToggle.IsChecked == true && !(_networkState?.NagleDisabled ?? false))
            actions.Add(("Nagle/TCP ACK", _networkService.ApplyNagleAsync));
        if (TcpNagleToggle.IsChecked != true && (_networkState?.NagleDisabled ?? false))
            actions.Add(("Nagle/TCP ACK (padrão)", _networkService.RestoreNagleAsync));

        if (TcpAutoTuneToggle.IsChecked == true && !(_networkState?.AutoTuningNormal ?? false))
            actions.Add(("Auto-Tuning = normal", _networkService.SetTcpAutoTuningAsync));
        // Faltava o caminho de volta: desmarcar o toggle não executava nada e o
        // estado voltava a normal na releitura, parecendo que a opção não colava.
        if (TcpAutoTuneToggle.IsChecked != true && (_networkState?.AutoTuningNormal ?? false))
            actions.Add(("Auto-Tuning = disabled", _networkService.RestoreTcpAutoTuningAsync));

        if (TcpThrottleToggle.IsChecked == true && !(_networkState?.BandwidthThrottlingDisabled ?? false))
            actions.Add(("Bandwidth Throttling", _networkService.ApplyBandwidthThrottlingAsync));
        if (TcpThrottleToggle.IsChecked != true && (_networkState?.BandwidthThrottlingDisabled ?? false))
            actions.Add(("Bandwidth Throttling (padrão)", _networkService.RestoreBandwidthThrottlingAsync));

        if (TcpEcnToggle.IsChecked == true && !(_networkState?.EcnEnabled ?? false))
            actions.Add(("ECN habilitado", _networkService.EnableEcnAsync));
        if (TcpEcnToggle.IsChecked != true && (_networkState?.EcnEnabled ?? false))
            actions.Add(("ECN desabilitado", _networkService.EnableEcnDefaultAsync));

        if (actions.Count == 0)
        {
            SetStatus("Nenhuma alteração TCP/IP pendente");
            NetworkTcpStatus.Text = "Nenhuma alteração TCP/IP pendente: os toggles já refletem o estado do Windows.";
            _toastManager.Show("Nenhuma alteração TCP/IP pendente.");
            return;
        }

        if (!ProcessRunner.IsAdministrator())
        {
            const string aviso = "Ajustes TCP/IP gravam em HKLM e no netsh: feche e reabra o Aetheris como Administrador.";
            NetworkTcpStatus.Text = aviso;
            SetStatus("Elevação necessária para TCP/IP");
            _toastManager.Show(aviso, true);
            return;
        }

        _toastManager.Show($"Aplicando {actions.Count} ajuste(s) TCP/IP. A conexão pode oscilar brevemente.", true);

        ApplyNetworkTcpButton.IsEnabled = false;
        NetworkTcpSpinner.Visibility = Visibility.Visible;
        SetBusy(true, "Aplicando TCP/IP...");

        var aplicados = new List<string>();
        var falhas = new List<string>();
        try
        {
            // Sem break: uma recusa em um ajuste não deve cancelar os demais.
            foreach (var (label, run) in actions)
            {
                try
                {
                    var result = await run();
                    if (result.Success)
                    {
                        aplicados.Add(label);
                    }
                    else
                    {
                        falhas.Add(string.IsNullOrWhiteSpace(result.Detail)
                            ? $"{label}: {result.Message}"
                            : $"{label}: {result.Message} ({result.Detail})");
                    }
                }
                catch (Exception exception)
                {
                    falhas.Add($"{label}: {exception.Message}");
                }
            }

            await RefreshNetworkStateAsync();

            if (falhas.Count == 0)
            {
                var mensagem = $"TCP/IP aplicado: {string.Join(", ", aplicados)}.";
                NetworkTcpStatus.Text = mensagem;
                SetStatus(mensagem);
                _toastManager.Show("Ajustes TCP/IP selecionados aplicados; o estado foi consultado novamente.");
            }
            else
            {
                var detalhe = string.Join("  ·  ", falhas);
                NetworkTcpStatus.Text = aplicados.Count > 0
                    ? $"Aplicados: {string.Join(", ", aplicados)}. Recusados pelo Windows → {detalhe}"
                    : $"O Windows recusou as alterações → {detalhe}";
                SetStatus($"{falhas.Count} ajuste(s) TCP/IP falharam");
                _toastManager.Show(falhas[0], true);
            }
        }
        catch (Exception exception)
        {
            var message = $"Falha ao aplicar TCP/IP: {exception.Message}";
            NetworkTcpStatus.Text = message;
            SetStatus(message);
            _toastManager.Show(message, true);
        }
        finally
        {
            SetBusy(false, "TCP/IP atualizado");
            NetworkTcpSpinner.Visibility = Visibility.Collapsed;
            ApplyNetworkTcpButton.IsEnabled = true;
        }
    }

    private async void PingNetwork_Click(object sender, RoutedEventArgs e)
    {
        SetBusy(true, "Testando ping...");
        var result = await _networkService.PingAsync(NetworkPingHostBox.Text);
        NetworkPingResult.Text = result.Received == 0
            ? $"{result.Host}: 100% de perda em {result.Sent} tentativas"
            : $"{result.Host}: média {result.AverageMs:0} ms · perda {result.LossPercent:0}% ({result.Received}/{result.Sent})";
        SetBusy(false, "Teste de ping concluído");
        _toastManager.Show(NetworkPingResult.Text, result.Received == 0);
    }

    private void OpenNetworkConnections_Click(object sender, RoutedEventArgs e) => OpenUri("ncpa.cpl");

    private async void ResetTcpStack_Click(object sender, RoutedEventArgs e)
    {
        var result = await ConfirmNetworkActionAsync("Resetando a pilha TCP/IP. A conexão pode ser interrompida e exigir reinicialização.", _networkService.ResetTcpStackAsync);
        if (!result.Success) _toastManager.Show(result.Message, true);
    }

    private async void RestartNetworkAdapters_Click(object sender, RoutedEventArgs e)
    {
        var result = await ConfirmNetworkActionAsync("Reiniciando todos os adaptadores físicos ativos. A conexão será interrompida temporariamente.", _networkService.RestartAdaptersAsync);
        if (!result.Success) _toastManager.Show(result.Message, true);
    }

    private void OpenNetworkSettings_Click(object sender, RoutedEventArgs e) => OpenUri("ms-settings:network-status");

    private void OpenNetworkTools_Click(object sender, RoutedEventArgs e) => OpenUri("ms-settings:network-status");

    private void OpenWindowsAppsSettings_Click(object sender, RoutedEventArgs e) => OpenUri("ms-settings:appsfeatures");
}

