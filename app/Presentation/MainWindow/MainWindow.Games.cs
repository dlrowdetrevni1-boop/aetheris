using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;

namespace DlrowOptimizer;

/// <summary>
/// Tela Jogos. À esquerda, os jogos do <see cref="GameCatalog"/> com o que foi encontrado deles
/// neste PC; à direita, o jogo escolhido: iniciar, dar prioridade enquanto ele está aberto e
/// aplicar um perfil ao arquivo de configuração. A mira vale para qualquer jogo.
///
/// A procura completa (lojas, menu Iniciar, arquivos) roda quando a tela abre e no botão. Com a
/// tela aberta, um timer relê só a lista de processos.
/// </summary>
public partial class MainWindow
{
    // 96 px cobrem os 36 pontos da amostra até 250% de escala do Windows.
    private const int CrosshairPreviewPixels = 96;

    private readonly GameLibraryService _gameLibrary = new();

    private readonly GameSettingsService _gameSettings = new();

    private readonly ObservableCollection<GameEntryViewModel> _games =
        new(GameCatalog.Library.Select(game => new GameEntryViewModel(game)));

    private readonly DispatcherTimer _gamesRefreshTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    private GameProfile _gameProfile = GameProfile.Performance;

    /// <summary>O jogo cujo arquivo está na tela: o de outro jogo some antes de a leitura nova chegar.</summary>
    private GameEntryViewModel? _gameConfigOwner;

    /// <summary>Numera as leituras do arquivo, para uma leitura antiga não sobrescrever a mais nova.</summary>
    private int _gameConfigRequest;

    private bool _gamesScanned;

    /// <summary>Verdadeiro depois que a pessoa escolhe um jogo: a procura não troca mais a escolha.</summary>
    private bool _gameChosenByUser;

    private bool _gamesScanning;

    private bool _gamesPolling;

    private bool _gameConfigBusy;

    private bool _synchronizingGamesUi;

    private CrosshairOverlayWindow? _crosshairOverlay;

    private GameEntryViewModel? SelectedGame => GameList.SelectedItem as GameEntryViewModel;

    private CrosshairStyleDefinition SelectedCrosshair =>
        (CrosshairList.SelectedItem as CrosshairChoice)?.Style ?? CrosshairCatalog.All[0];

    private void InitializeGamesPage()
    {
        GameList.ItemsSource = _games;
        _gamesRefreshTimer.Tick += async (_, _) => await RefreshRunningGamesAsync();

        _synchronizingGamesUi = true;
        GameProfilePerformanceRadio.IsChecked = true;
        GameList.SelectedIndex = 0;
        _synchronizingGamesUi = false;
    }

    /// <summary>A tela abriu: procura os jogos de novo e passa a acompanhar os processos.</summary>
    private void OpenGamesPage()
    {
        if (CrosshairList.ItemsSource is null)
        {
            _synchronizingGamesUi = true;
            CrosshairList.ItemsSource = CrosshairCatalog.LoadChoices(CrosshairPreviewPixels);
            CrosshairList.SelectedIndex = 0;
            _synchronizingGamesUi = false;
            ShowCrosshairState();
        }

        if (!_gamesRefreshTimer.IsEnabled) _gamesRefreshTimer.Start();
        _ = ScanGamesAsync();
    }

    private async void GamesRefresh_Click(object sender, RoutedEventArgs e) => await ScanGamesAsync();

    private async Task ScanGamesAsync()
    {
        if (_gamesScanning) return;
        _gamesScanning = true;
        GamesRefreshButton.IsEnabled = false;
        try
        {
            var found = await Task.Run(() =>
            {
                var installs = _gameLibrary.Scan();
                var configFiles = GameCatalog.Library
                    .Where(_gameSettings.HasFile)
                    .Select(game => game.Id)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                return (Installs: installs, ConfigFiles: configFiles, Running: GameProcesses.ReadLibrary());
            });

            foreach (var entry in _games)
            {
                var scanned = found.Installs.FirstOrDefault(item => item.Game.Id == entry.Game.Id);
                entry.SetScan(scanned?.Install, found.ConfigFiles.Contains(entry.Game.Id), scanned?.StartMenuUnread == true);
                entry.SetProcesses(found.Running.GetValueOrDefault(entry.Game.Id) ?? []);
            }

            _gamesScanned = true;
            SortGames();
            ShowGamesLead();

            // Até a pessoa escolher um jogo, fica aberto o do topo: um jogo aberto ou encontrado.
            var shown = SelectedGame;
            if (!_gameChosenByUser)
            {
                _synchronizingGamesUi = true;
                GameList.SelectedIndex = 0;
                _synchronizingGamesUi = false;
            }

            // Se a escolha mudou, a própria lista já mostrou o jogo novo.
            if (SelectedGame == shown) ShowSelectedGame();
        }
        catch (Exception exception)
        {
            AppLogger.Error("A procura de jogos falhou", exception);
            SetLiveText(GamesLead, "A procura não terminou. Use Procurar de novo.");
        }
        finally
        {
            _gamesScanning = false;
            GamesRefreshButton.IsEnabled = true;
        }
    }

    /// <summary>Relê só os processos: quem abriu, quem fechou e a prioridade do jogo escolhido.</summary>
    private async Task RefreshRunningGamesAsync()
    {
        if (_gamesPolling || _gamesScanning || !_gamesScanned) return;
        _gamesPolling = true;
        try
        {
            var running = await Task.Run(GameProcesses.ReadLibrary);
            var selected = SelectedGame;
            var anyChanged = false;
            var selectedChanged = false;
            foreach (var entry in _games)
            {
                if (!entry.SetProcesses(running.GetValueOrDefault(entry.Game.Id) ?? [])) continue;
                anyChanged = true;
                selectedChanged |= entry == selected;
            }

            if (anyChanged) ShowGamesLead();
            if (selected is null) return;

            if (selectedChanged)
            {
                ShowGameHeader(selected);
                // Um jogo que acabou de fechar regravou a própria configuração.
                _ = LoadGameConfigAsync(selected);
            }

            ShowGamePriority(selected, GameProcesses.ReadPriority(selected.ProcessIds));
        }
        catch (Exception exception)
        {
            AppLogger.Error("A leitura dos jogos abertos falhou", exception);
        }
        finally
        {
            _gamesPolling = false;
        }
    }

    /// <summary>Abertos primeiro, depois os encontrados, depois os que faltam; dentro de cada grupo, a ordem do catálogo.</summary>
    private void SortGames()
    {
        var ordered = GameCatalog.Library
            .Select(game => _games.First(entry => entry.Game == game))
            .OrderBy(entry => entry.IsRunning ? 0 : entry.IsFound ? 1 : 2)
            .ToList();

        for (var index = 0; index < ordered.Count; index++)
        {
            var current = _games.IndexOf(ordered[index]);
            if (current != index) _games.Move(current, index);
        }
    }

    private void ShowGamesLead()
    {
        var found = _games.Count(entry => entry.IsFound);
        var running = _games.Count(entry => entry.IsRunning);
        var text = found switch
        {
            0 => "Nenhum jogo desta lista foi encontrado neste PC.",
            1 => "1 jogo encontrado",
            _ => $"{found} jogos encontrados"
        };
        if (found > 0)
        {
            // A frase cabe em uma linha da coluna da lista: abrir um jogo não empurra a lista.
            text += running switch
            {
                0 => ".",
                1 => found == 1 ? ", aberto agora." : ", 1 aberto agora.",
                _ => $", {running} abertos agora."
            };
        }

        // Sem o menu Iniciar, a falta dos jogos que só ele mostra não está provada.
        if (_games.Any(entry => entry.IsScanned && !entry.IsFound && entry.StartMenuUnread)) text += " O menu Iniciar não pôde ser lido.";

        SetLiveText(GamesLead, text);
    }

    private void GameList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_synchronizingGamesUi) _gameChosenByUser = true;
        GamesScroll.ScrollToTop();
        ShowSelectedGame();
    }

    private void ShowSelectedGame()
    {
        if (SelectedGame is not { } entry) return;

        GameDetailTitle.Text = entry.Name;
        ShowGameHeader(entry);
        ShowGamePriority(entry, GameProcesses.ReadPriority(entry.ProcessIds));
        _ = LoadGameConfigAsync(entry);
    }

    private void ShowGameHeader(GameEntryViewModel entry)
    {
        SetLiveText(GameDetailState, DescribeGame(entry));

        var launch = entry.IsRunning ? null : entry.Install?.Launch;
        GameLaunchButton.Visibility = launch is null ? Visibility.Collapsed : Visibility.Visible;
        if (launch is not null) GameLaunchButton.Content = launch.ButtonLabel;
    }

    /// <summary>O que o Aetheris sabe do jogo agora: se está aberto e a prova de que está instalado.</summary>
    private static string DescribeGame(GameEntryViewModel entry)
    {
        var game = entry.Game;
        var sentences = new List<string>();

        if (entry.IsRunning)
        {
            sentences.Add(game.RunsInEmulator
                ? "Um emulador Android está aberto agora. O Aetheris vê o emulador, não o que roda dentro dele."
                : "Aberto agora.");
        }

        if (!entry.IsScanned)
        {
            if (!entry.IsRunning) sentences.Add("Procurando neste PC");
        }
        else if (entry.Install is { } install)
        {
            sentences.Add(install.Location is null ? $"{install.Evidence}." : $"{install.Evidence} em {install.Location}.");
            if (game.RunsInEmulator && !entry.IsRunning) sentences.Add($"O {game.Name} roda dentro do emulador.");
            if (install.Launch is null) sentences.Add("O programa que o inicia não foi encontrado, então o Aetheris não tem por onde abri-lo.");
        }
        else if (!entry.IsRunning)
        {
            sentences.Add(
                entry.HasConfigFile ? "A instalação não foi encontrada, mas o arquivo de configuração do jogo está neste PC." :
                entry.StartMenuUnread ? (game.RunsInEmulator
                    ? "O menu Iniciar não pôde ser lido, então o Aetheris não sabe se há um emulador Android neste PC. Use Procurar de novo."
                    : $"O menu Iniciar não pôde ser lido, então o Aetheris não sabe se o {game.Name} está neste PC. Use Procurar de novo.") :
                game.RunsInEmulator ? "Nenhum emulador Android foi encontrado no menu Iniciar. O Aetheris procura BlueStacks, MSI App Player, LDPlayer, MEmu, GameLoop e Nox." :
                $"Não encontrado neste PC. O Aetheris procura {DescribeProbes(game)}.");
        }

        return string.Join(" ", sentences);
    }

    private static string DescribeProbes(GameDefinition game)
    {
        var places = game.Probes
            .Select(probe => probe switch
            {
                SteamProbe => "na biblioteca da Steam",
                EpicProbe => "no Epic Games Launcher",
                RiotProbe => "no Riot Client",
                StartMenuProbe => "no menu Iniciar",
                _ => "na pasta padrão do jogo"
            })
            .Distinct()
            .ToList();
        return places.Count == 1 ? places[0] : string.Join(", ", places.Take(places.Count - 1)) + " e " + places[^1];
    }

    private async void GameLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { Install.Launch: { } launch } entry) return;

        GameLaunchButton.IsEnabled = false;
        try
        {
            var outcome = await Task.Run(() => GameLibraryService.Launch(launch));
            var subject = entry.Game.RunsInEmulator ? "o emulador" : $"o {entry.Name}";
            if (!outcome.Started)
            {
                var byHand = entry.Game.RunsInEmulator ? "pelo menu Iniciar" : "pelo menu Iniciar ou pelo aplicativo da loja";
                Notify($"O Aetheris não abriu {subject}. {outcome.Failure} Você pode abri-lo por conta própria, {byHand}.", failed: true);
                return;
            }

            Notify($"O Windows recebeu o pedido para abrir {subject}.");

            // O jogo leva alguns segundos para aparecer na lista de processos; até lá o botão não repete o pedido.
            await Task.Delay(TimeSpan.FromSeconds(4));
        }
        catch (Exception exception)
        {
            AppLogger.Error("O pedido para abrir o jogo falhou", exception, new { jogo = entry.Game.Id });
            Notify("O pedido para abrir o jogo falhou. O registro do Aetheris tem os detalhes.", true);
        }
        finally
        {
            GameLaunchButton.IsEnabled = true;
        }
    }

    private void ShowGamePriority(GameEntryViewModel entry, GamePriorityState state)
    {
        _synchronizingGamesUi = true;
        GamePriorityToggle.IsChecked = state == GamePriorityState.Raised;
        _synchronizingGamesUi = false;
        GamePriorityToggle.IsEnabled = state is GamePriorityState.Normal or GamePriorityState.Raised;

        if (GamePriorityToggle.IsEnabled)
        {
            SetRowState(GamePriorityText, state == GamePriorityState.Raised);
            return;
        }

        GamePriorityText.Text = state == GamePriorityState.Blocked ? "Bloqueado pelo jogo" :
            entry.Game.RunsInEmulator ? "Emulador fechado" : "Jogo fechado";
        GamePriorityText.Foreground = ThemeBrush("ThemeTextMuted", "#7D808D");
        AutomationProperties.SetName(GamePriorityText, GamePriorityText.Text);
    }

    private void GamePriority_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingGamesUi || SelectedGame is not { } entry) return;

        var raise = GamePriorityToggle.IsChecked == true;
        var change = GameProcesses.SetPriority(entry.ProcessIds, raise);
        ShowGamePriority(entry, change.State);

        if (change.Refused)
        {
            var message = $"O Windows negou a mudança de prioridade do {entry.Name}. Jogos com proteção contra trapaça costumam bloquear isso.";
            Notify(message, true);
        }
        else if (change.State == GamePriorityState.NotRunning)
        {
            SetStatus($"O {entry.Name} fechou antes de a prioridade mudar.");
        }
        else
        {
            Notify(raise
                ? $"{entry.Name} em prioridade acima do normal até fechar."
                : $"{entry.Name} de volta à prioridade normal.");
        }
    }

    private void GameProfile_Checked(object sender, RoutedEventArgs e)
    {
        if (_synchronizingGamesUi ||
            sender is not RadioButton { Tag: string tag } ||
            !Enum.TryParse<GameProfile>(tag, out var profile))
        {
            return;
        }

        _gameProfile = profile;
        if (SelectedGame is { } entry) _ = LoadGameConfigAsync(entry);
    }

    /// <summary>Lê o arquivo de configuração do jogo diante do perfil escolhido e mostra o resultado.</summary>
    private async Task LoadGameConfigAsync(GameEntryViewModel entry)
    {
        var request = ++_gameConfigRequest;
        if (entry.Game.Config is null)
        {
            _gameConfigOwner = entry;
            ShowGameConfig(entry, GameConfigState.Unavailable(GameConfigAvailability.NotSupported), _gameProfile);
            return;
        }

        if (_gameConfigOwner != entry)
        {
            _gameConfigOwner = entry;
            GameConfigBody.Visibility = Visibility.Collapsed;
            GameConfigPath.Visibility = Visibility.Collapsed;
            GameConfigLead.Text = "Lendo o arquivo de configuração";
        }

        var profile = _gameProfile;
        GameConfigState state;
        try
        {
            state = await Task.Run(() => _gameSettings.Read(entry.Game, profile));
        }
        catch (Exception exception)
        {
            AppLogger.Error("A leitura do arquivo de configuração falhou", exception, new { jogo = entry.Game.Id });
            state = GameConfigState.Unavailable(GameConfigAvailability.Unreadable);
        }

        if (request == _gameConfigRequest) ShowGameConfig(entry, state, profile);
    }

    private void ShowGameConfig(GameEntryViewModel entry, GameConfigState state, GameProfile profile)
    {
        var hasRows = state.Availability == GameConfigAvailability.Ready && state.Rows.Count > 0;
        GameConfigBody.Visibility = hasRows ? Visibility.Visible : Visibility.Collapsed;
        GameConfigPath.Text = state.FilePath ?? string.Empty;
        GameConfigPath.Visibility = state.FilePath is null ? Visibility.Collapsed : Visibility.Visible;

        SetLiveText(GameConfigLead, state.Availability switch
        {
            GameConfigAvailability.NotSupported => entry.Game.RunsInEmulator
                ? $"O {entry.Name} guarda os ajustes dentro do emulador, fora do alcance do Aetheris."
                : $"O Aetheris não altera o arquivo de configuração do {entry.Name}.",
            GameConfigAvailability.FileNotFound => $"O arquivo ainda não está neste PC. O {entry.Name} o cria na primeira vez que abre.",
            GameConfigAvailability.Unreadable => "O Windows não deixou ler o arquivo de configuração.",
            _ when !hasRows => "O arquivo existe, mas não tem nenhuma das linhas que o Aetheris sabe alterar.",
            _ => "O Aetheris troca só o valor das linhas abaixo e guarda uma cópia do arquivo antes."
        });
        if (!hasRows) return;

        GameConfigRows.ItemsSource = state.Rows;

        var profileName = GameSettingsService.ProfileName(profile);
        SetLiveText(GameConfigSummary,
            entry.IsRunning ? $"Feche o {entry.Name} para aplicar. Um jogo aberto regrava o arquivo ao sair." :
            state.IsReadOnly ? "O arquivo está marcado como somente leitura. Desmarque essa opção nas propriedades dele para o Aetheris poder alterá-lo." :
            state.PendingChanges switch
            {
                0 => $"O arquivo já está igual ao perfil {profileName}.",
                1 => $"1 linha muda com o perfil {profileName}.",
                var pending => $"{pending} linhas mudam com o perfil {profileName}."
            });

        var writable = !_gameConfigBusy && !entry.IsRunning && !state.IsReadOnly;
        GameConfigApplyButton.IsEnabled = writable && state.PendingChanges > 0;
        GameConfigRestoreButton.IsEnabled = writable && state.CanRestore;
        GameConfigRestoreButton.Visibility = state.BackupTakenAt is null ? Visibility.Collapsed : Visibility.Visible;

        GameConfigBackupText.Visibility = state.BackupTakenAt is null ? Visibility.Collapsed : Visibility.Visible;
        if (state.BackupTakenAt is { } taken)
        {
            var saved = DisplayCulture.Format($"Cópia de antes da última aplicação guardada em {taken:dd/MM/yyyy} às {taken:HH:mm}.");
            GameConfigBackupText.Text = state.CanRestore ? saved : saved + " O arquivo está igual a ela.";
        }
    }

    private async void GameConfigApply_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } entry) return;
        var profile = _gameProfile;
        await ChangeGameConfigAsync(entry, running => _gameSettings.Apply(entry.Game, profile, running));
    }

    private async void GameConfigRestore_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } entry) return;
        await ChangeGameConfigAsync(entry, running => _gameSettings.Restore(entry.Game, running));
    }

    /// <summary>
    /// Grava no arquivo de configuração e relê a tela. <paramref name="change"/> recebe se o jogo
    /// está aberto neste instante, porque um jogo aberto regravaria o arquivo ao sair.
    /// </summary>
    private async Task ChangeGameConfigAsync(GameEntryViewModel entry, Func<bool, GameConfigResult> change)
    {
        if (_gameConfigBusy) return;
        _gameConfigBusy = true;
        GameConfigApplyButton.IsEnabled = false;
        GameConfigRestoreButton.IsEnabled = false;

        GameConfigResult result;
        try
        {
            // A lista de processos é relida aqui: a da tela pode ter até dois segundos.
            result = await Task.Run(() => change(GameProcesses.ReadLibrary().ContainsKey(entry.Game.Id)));
        }
        catch (Exception exception)
        {
            AppLogger.Error("A alteração do arquivo de configuração falhou", exception, new { jogo = entry.Game.Id });
            result = new GameConfigResult(false, "O arquivo de configuração não foi alterado por causa de um erro. O registro do Aetheris tem os detalhes.");
        }

        _gameConfigBusy = false;
        Notify(result.Message, !result.Success);

        // Relê o arquivo do jogo que está na tela agora, que pode já ser outro.
        if (SelectedGame is { } current) await LoadGameConfigAsync(current);
    }

    private void CrosshairList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_synchronizingGamesUi) return;
        if (_crosshairOverlay is { } overlay)
        {
            overlay.ApplyStyle(SelectedCrosshair);
            Notify(CrosshairOnScreenText);
        }
        ShowCrosshairState();
    }

    private string CrosshairOnScreenText => $"Mira {SelectedCrosshair.Name} no centro do monitor principal.";

    private void Crosshair_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingGamesUi) return;

        if (CrosshairToggle.IsChecked == true)
        {
            ShowCrosshairOverlay();
            return;
        }

        CloseCrosshairOverlay();
        Notify("Mira fechada.");
    }

    private void ShowCrosshairOverlay()
    {
        if (_crosshairOverlay is not null) return;

        try
        {
            var overlay = new CrosshairOverlayWindow(SelectedCrosshair);
            overlay.Closed += (_, _) =>
            {
                if (_crosshairOverlay == overlay) _crosshairOverlay = null;
                ShowCrosshairState();
            };
            overlay.Show();
            _crosshairOverlay = overlay;
            Notify(CrosshairOnScreenText);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            AppLogger.Error("A janela da mira não abriu", exception);
            Notify("O Windows não abriu a janela da mira.", true);
        }

        ShowCrosshairState();
    }

    private void CloseCrosshairOverlay()
    {
        var overlay = _crosshairOverlay;
        _crosshairOverlay = null;
        overlay?.Close();
        ShowCrosshairState();
    }

    /// <summary>O interruptor e a palavra de estado seguem a janela da mira, que é a verdade.</summary>
    private void ShowCrosshairState()
    {
        var active = _crosshairOverlay is not null;
        _synchronizingGamesUi = true;
        CrosshairToggle.IsChecked = active;
        _synchronizingGamesUi = false;
        SetRowState(CrosshairState, active);
        CrosshairNameText.Text = SelectedCrosshair.Name;
    }

    /// <summary>Troca um texto anunciado por leitores de tela, só quando ele muda de fato.</summary>
    private static void SetLiveText(TextBlock block, string text)
    {
        if (block.Text == text) return;
        block.Text = text;
        UIElementAutomationPeer.FromElement(block)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
