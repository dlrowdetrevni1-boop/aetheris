using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DlrowOptimizer;

/// <summary>
/// Engenharia Pro: o acompanhamento de jogos, que troca o plano de energia só enquanto um jogo
/// está aberto, e a leitura de como a placa de vídeo e a de rede entregam interrupções.
/// </summary>
public partial class MainWindow
{
    private bool _synchronizingProUi;

    /// <summary>
    /// Liga a tela ao acompanhamento de jogos e o retoma quando a pessoa o deixou ligado da
    /// última vez. O serviço avisa de outra thread; a tela é atualizada na da interface.
    /// </summary>
    private void InitializeProEngineeringModule()
    {
        ProWatchedGamesText.Text = GameCatalog.WatchedNamesSentence;
        _gameWatcherService.OnStatusChanged += status => Dispatcher.BeginInvoke(() => ShowGameWatcherStatus(status));
        if (UserPreferencesStore.Current.WatchGames) _gameWatcherService.Start();
    }

    private void ShowGameWatcherStatus(GameWatcherStatus status)
    {
        // Um aviso do timer pode chegar depois do aviso de um Stop ou Start que veio em seguida:
        // o que não bate mais com o serviço já foi substituído e não volta para a tela.
        if (status.IsRunning != _gameWatcherService.IsRunning) return;

        _synchronizingProUi = true;
        ProWatcherToggle.IsChecked = status.IsRunning;
        _synchronizingProUi = false;
        SetRowState(ProWatcherState, status.IsRunning);

        ProWatcherGameText.Text = status.ActiveGameName is { } game
            ? $"{game}, processo {status.ActiveGamePid}"
            : status.IsRunning ? "Nenhum jogo da lista aberto" : "Acompanhamento desligado";

        var planRefused = status.ActiveGameName is not null && !status.PlanSwitched;
        ProWatcherNoticeText.Text = planRefused
            ? "O Windows não ativou o plano Alto desempenho para este jogo. Em Otimizações, aba Energia, o Aetheris recria esse plano quando ele não existe."
            : string.Empty;
        ProWatcherNotice.Visibility = planRefused ? Visibility.Visible : Visibility.Collapsed;

        SetStatus(status.Message);

        // O plano ativo pode ter acabado de mudar; as telas que o mostram são atualizadas juntas.
        _ = RefreshPowerPlanAsync();
    }

    private void ProWatcher_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingProUi || sender is not ToggleButton toggle) return;
        var enable = toggle.IsChecked == true;

        if (enable) _gameWatcherService.Start();
        else _gameWatcherService.Stop();

        try
        {
            var preferences = UserPreferencesStore.Load();
            preferences.WatchGames = enable;
            UserPreferencesStore.Save(preferences);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // O acompanhamento já mudou nesta sessão; só a escolha para a próxima abertura se perdeu.
            AppLogger.Error("Falha ao salvar a preferência do acompanhamento de jogos.", exception);
            Notify("A escolha vale agora, mas não foi salva para a próxima vez que o Aetheris abrir.", true);
        }
    }

    /// <summary>Lê os dispositivos fora da thread da interface; a leitura passa pelo WMI.</summary>
    private async Task RefreshMsiDevicesAsync()
    {
        ProMsiStatusText.Text = "Lendo os dispositivos";
        ProMsiStatusText.Visibility = Visibility.Visible;
        try
        {
            var devices = await Task.Run(MsiInterruptService.ReadPresentDevices);
            ProMsiItems.ItemsSource = devices;
            ProMsiStatusText.Text = "O Windows não listou placa de vídeo nem placa de rede ligada ao barramento PCI.";
            ProMsiStatusText.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception exception)
        {
            AppLogger.Warning("A leitura dos dispositivos PCI falhou", exception.Message);
            ProMsiItems.ItemsSource = null;
            ProMsiStatusText.Text = "O Windows não informou os dispositivos PCI.";
        }
    }

    private async void OpenOptimizationTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string category }) return;
        await OpenOptimizationPageAsync(category);
    }
}
