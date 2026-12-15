using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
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
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>
/// Biblioteca de jogos: varredura dos títulos suportados e aplicação de perfis em arquivos INI/VCFG.
/// Parte de <see cref="MainWindow"/> extraída do monólito original de 2.841 linhas.
/// </summary>
public partial class MainWindow
{
    private readonly GameLibraryService _gameLibraryService = new();

    private readonly GameOptimizationService _gameOptimizationService = new();

    private readonly DispatcherTimer _gamesRefreshTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    private readonly List<GameCardViewModel> _gameCards = GameLibraryService.Games.Select(g => new GameCardViewModel(g)).ToList();

    private GameCardViewModel? _selectedGameCard;
    private string _selectedSessionProfile = "Equilibrado";

    private CrosshairOverlayWindow? _crosshairOverlay;
    private CrosshairStyleDefinition _selectedCrosshair = CrosshairCatalog.All[0];
    private IReadOnlyList<GameOptimizationOption> _currentGameOptions = Array.Empty<GameOptimizationOption>();
    private string _freeFireTab = "Mira";

    private async Task RefreshGamesAsync()
    {
        if (!IsLoaded || !GamesPage.IsVisible) return;
        try
        {
            GamesLoadingSpinner.Visibility = Visibility.Visible;
            var states = await _gameLibraryService.ScanStrictAsync();
            foreach (var state in states)
            {
                var card = _gameCards.FirstOrDefault(c => c.Id == state.Id);
                card?.Update(state);
            }
            if (_selectedGameCard is not null && GameSettingsPanel.Visibility == Visibility.Visible)
            {
                GameSettingsAvailabilityText.Text = _selectedGameCard.CanConfigure
                    ? "EM EXECUÇÃO: otimizações de processo podem ser aplicadas agora."
                    : "FECHADO: abra o jogo para aplicar as otimizações de processo em tempo real.";
                GameSettingsAvailabilityText.Foreground = _selectedGameCard.CanConfigure ? ThemeBrush("SuccessBrush", "#2B9A67") : ThemeBrush("WarningBrush", "#B77A1E");
                GameSettingsApplyButton.IsEnabled = _selectedGameCard.CanConfigure;
            }
            var running = states.Count(s => s.Running);
            GamesStatusBadge.Text = running == 0 ? "Nenhum aberto" : $"{running} jogo(s) em execução";
            GamesStatusBadge.Foreground = running == 0 ? ThemeBrush("ThemeTextMuted", "#99999E") : ThemeBrush("SuccessBrush", "#2B9A67");
            ApplyGamesFilter();

            if (_selectedGameCard is null && _gameCards.Count > 0)
            {
                var defaultGame = _gameCards.FirstOrDefault(c => c.IsInstalled) ?? _gameCards[0];
                SelectGame(defaultGame);
            }
        }
        catch (Exception exception)
        {
            GamesStatusBadge.Text = "Monitor indisponível";
            GamesStatusBadge.Foreground = ThemeBrush("ThemeTextMuted", "#99999E");
            SetStatus($"Jogos: {exception.Message}");
        }
        finally
        {
            GamesLoadingSpinner.Visibility = Visibility.Collapsed;
        }
    }

    private async void RefreshGames_Click(object sender, RoutedEventArgs e)
    {
        await RefreshGamesAsync();
        SetStatus("Biblioteca de jogos atualizada.");
    }

    private void GamesFilterBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyGamesFilter();

    private void ApplyGamesFilter()
    {
        var query = GamesFilterBox?.Text?.Trim() ?? "";
        var filtered = _gameCards.Where(game => string.IsNullOrWhiteSpace(query)
            || game.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || game.Genre.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        if (GameCardsItemsControl != null) GameCardsItemsControl.ItemsSource = filtered;
        if (InstalledGamesItemsControl != null) InstalledGamesItemsControl.ItemsSource = filtered.Where(g => g.IsInstalled).ToList();
        if (PopularGamesItemsControl != null) PopularGamesItemsControl.ItemsSource = filtered;

        var visible = filtered.Count;
        if (GamesLibrarySummary != null)
        {
            GamesLibrarySummary.Text = string.IsNullOrWhiteSpace(query)
                ? $"{_gameCards.Count} jogos suportados"
                : $"{visible} resultado(s)";
        }
    }

    private void GameCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.DataContext is GameCardViewModel card) SelectGame(card);
    }

    private void SelectGame(GameCardViewModel card)
    {
        EnsureCrosshairCatalog();
        foreach (var item in _gameCards) item.IsSelected = ReferenceEquals(item, card);
        _selectedGameCard = card;
        LoadGameOptions(card);

        if (GameSettingsTitle != null) GameSettingsTitle.Text = card.Name;
        if (GameDetailSynopsisText != null) GameDetailSynopsisText.Text = card.Synopsis;
        if (GameDetailReleaseDateText != null) GameDetailReleaseDateText.Text = card.ReleaseDate;
        if (GameDetailDeveloperText != null) GameDetailDeveloperText.Text = card.Developer;
        if (GameDetailGenreBadge != null) GameDetailGenreBadge.Text = card.Genre;
        if (GameDetailPosterImage != null && !string.IsNullOrEmpty(card.PosterUrl))
        {
            try
            {
                GameDetailPosterImage.Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(card.PosterUrl));
            }
            catch { }
        }

        if (GameDetailLauncherButton != null)
        {
            GameDetailLauncherButton.Content = $"Iniciar ({card.SelectedLauncherName})";
        }

        if (GameSettingsAvailabilityText != null)
        {
            GameSettingsAvailabilityText.Text = card.CanConfigure
                ? "EM EXECUÇÃO · perfil e prioridade podem ser aplicados agora."
                : (card.IsInstalled ? "INSTALADO NO PC · pronto para iniciar ou configurar hardware." : "DISPONÍVEL · abra ou instale para sincronizar.");
            GameSettingsAvailabilityText.Foreground = card.CanConfigure 
                ? ThemeBrush("SuccessBrush", "#2B9A67") 
                : (card.IsInstalled ? ThemeBrush("ThemeAccent", "#3B82F6") : ThemeBrush("WarningBrush", "#B77A1E"));
        }

        if (GameOptimizationStatusText != null) GameOptimizationStatusText.Text = card.StatusText;
        if (GameSettingsApplyButton != null) GameSettingsApplyButton.IsEnabled = card.CanConfigure;
        if (GameRevertAllButton != null) GameRevertAllButton.IsEnabled = true;

        if (GameSettingsPanel != null) GameSettingsPanel.Visibility = Visibility.Visible;

        GameOptimizationTabPanel.Visibility = Visibility.Visible;
        GameToolsPanel.Visibility = Visibility.Collapsed;
        GameOverlayPanel.Visibility = Visibility.Collapsed;
        FreeFirePanel.Visibility = card.Id == "FreeFire" ? Visibility.Visible : Visibility.Collapsed;
        var standardTabVisibility = card.Id == "FreeFire" ? Visibility.Collapsed : Visibility.Visible;
        GameToolsTabButton.Visibility = standardTabVisibility;
        GameOptimizationTabButton.Visibility = standardTabVisibility;
        GameOverlayTabButton.Visibility = standardTabVisibility;
        if (card.Id == "FreeFire")
        {
            GameOptimizationTabPanel.Visibility = Visibility.Collapsed;
            GameToolsPanel.Visibility = Visibility.Collapsed;
            GameOverlayPanel.Visibility = Visibility.Collapsed;
        }
        SetGameTabStyle("Optimization");
        if (card.Id == "FreeFire") BuildFreeFirePanel();
    }

    private void LaunchGameButton_Click(object sender, RoutedEventArgs e)
    {
        var card = (sender as FrameworkElement)?.DataContext as GameCardViewModel ?? _selectedGameCard;
        if (card is null) return;

        bool success = GameLibraryService.LaunchGame(card.Id, card.SelectedLauncherId);
        if (success)
        {
            _toastManager.Show($"Iniciando {card.Name} através de {card.SelectedLauncherName}...", false);
            SetStatus($"Jogo iniciado: {card.Name} via {card.SelectedLauncherName}.");
            _ = RefreshGamesAsync();
        }
        else
        {
            _toastManager.Show($"Não foi possível iniciar {card.Name} por {card.SelectedLauncherName}. Verifique se o launcher está instalado.", true);
        }
    }

    private void OpenLauncherSelector_Click(object sender, RoutedEventArgs e)
    {
        var button = sender as Button;
        var card = button?.DataContext as GameCardViewModel ?? _selectedGameCard;
        if (card is null || card.Launchers.Count == 0) return;

        var contextMenu = new ContextMenu();
        foreach (var launcher in card.Launchers)
        {
            var item = new MenuItem
            {
                Header = launcher.IsPrimary ? $"{launcher.Name} (Recomendado)" : launcher.Name,
                IsChecked = launcher.Id == card.SelectedLauncherId,
                Tag = launcher.Id
            };
            item.Click += (s, args) =>
            {
                card.SelectedLauncherId = launcher.Id;
                if (GameDetailLauncherButton != null)
                {
                    GameDetailLauncherButton.Content = $"Iniciar ({card.SelectedLauncherName})";
                }
                _toastManager.Show($"Launcher definido para {card.Name}: {launcher.Name}", false);
            };
            contextMenu.Items.Add(item);
        }

        contextMenu.PlacementTarget = button;
        contextMenu.IsOpen = true;
    }

    private void OpenHardwareCustomization_Click(object sender, RoutedEventArgs e)
    {
        var card = (sender as FrameworkElement)?.DataContext as GameCardViewModel ?? _selectedGameCard;
        if (card is null) return;

        // O dialog informa que as opcoes de afinidade estao indisponiveis.
        // Fechar o dialogo nao pode ser interpretado como uma otimizacao aplicada.
        GameHardwareDialog.ShowDialog(card);
    }
    private async void BoostGame_Click(object sender, RoutedEventArgs e)
    {
        var card = (sender as FrameworkElement)?.DataContext as GameCardViewModel ?? _selectedGameCard;
        if (card is null) return;

        try
        {
            int boosted = await _gameLibraryService.BoostAsync(card.Id);
            if (boosted <= 0)
            {
                card.ModifiedProcessCount = 0;
                card.PendingActionsCount = 1;
                _toastManager.Show($"Nenhum processo de {card.Name} foi alterado. Abra o jogo e tente novamente; a prioridade pode não estar disponível para todos os processos.", true);
                SetStatus($"Impulso não aplicado: nenhum processo alterado para {card.Name}.");
                await RefreshGamesAsync();
                return;
            }

            card.ModifiedProcessCount = boosted;
            card.PendingActionsCount = 0;
            _toastManager.Show($"Prioridade de processo ajustada para {boosted} processo(s) de {card.Name}. Nenhuma limpeza de cache foi executada; verifique o resultado no jogo.", false);
            SetStatus($"Prioridade de processo confirmada para {card.Name} ({boosted} processo(s)).");
            await RefreshGamesAsync();
        }
        catch (Exception ex)
        {
            _toastManager.Show($"Falha ao impulsionar jogo: {ex.Message}", true);
        }
    }

    private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
    {
        var card = (sender as FrameworkElement)?.DataContext as GameCardViewModel ?? _selectedGameCard;
        if (card is null) return;

        card.IsFavorite = !card.IsFavorite;
        _toastManager.Show(card.IsFavorite ? $"{card.Name} adicionado aos favoritos!" : $"{card.Name} removido dos favoritos.", false);
    }

    private void GlobalPreset_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton radio || radio.IsChecked != true) return;
        var tag = radio.Tag?.ToString();
        _selectedSessionProfile = tag == "Advanced" ? "Desempenho" : "Equilibrado";
        UpdateSessionProfileButtons();
        if (_selectedGameCard is not null && GameSettingsPanel.Visibility == Visibility.Visible)
            ApplySessionProfileToCurrentGame();

        _toastManager.Show(
            $"Perfil {_selectedSessionProfile} selecionado. Revise as opções e clique em Aplicar perfil ao jogo para executar.",
            false);
    }

    private void GameModeProfile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var profile = button.Tag?.ToString();
        if (profile is not ("Equilibrado" or "Desempenho" or "Personalizado")) return;

        _selectedSessionProfile = profile;
        UpdateSessionProfileButtons();
        if (_selectedGameCard is not null && GameSettingsPanel.Visibility == Visibility.Visible)
            ApplySessionProfileToCurrentGame();

        var message = GameSettingsPanel.Visibility == Visibility.Visible && _selectedGameCard is not null
            ? $"Perfil {_selectedSessionProfile} preparado para {_selectedGameCard.Name}. Nenhum arquivo foi alterado ainda."
            : $"Perfil {_selectedSessionProfile} selecionado para o próximo jogo. Nenhuma alteração foi aplicada.";
        _toastManager.Show(message, false);
    }

    private void UpdateSessionProfileButtons()
    {
        var primary = (Style)FindResource("PrimaryButton");
        var secondary = (Style)FindResource("SecondaryButton");
        if (GameProfileBalancedButton is null || GameProfilePerformanceButton is null || GameProfileCustomButton is null) return;

        GameProfileBalancedButton.Style = _selectedSessionProfile == "Equilibrado" ? primary : secondary;
        GameProfilePerformanceButton.Style = _selectedSessionProfile == "Desempenho" ? primary : secondary;
        GameProfileCustomButton.Style = _selectedSessionProfile == "Personalizado" ? primary : secondary;
    }

    private void ApplySessionProfileToCurrentGame()
    {
        if (GameOptimizationOptionsItemsControl is null || GameFpsPresetDetailText is null) return;

        switch (_selectedSessionProfile)
        {
            case "Equilibrado":
                GamePresetBalancedRadio.IsChecked = true;
                ApplyGameFpsPreset();
                break;
            case "Desempenho":
                GamePresetCompetitiveRadio.IsChecked = true;
                ApplyGameFpsPreset();
                break;
            default:
                GamePresetBalancedRadio.IsChecked = false;
                GamePresetCompetitiveRadio.IsChecked = false;
                GamePresetQualityRadio.IsChecked = false;
                foreach (var option in _currentGameOptions) option.IsSelected = false;
                GameOptimizationOptionsItemsControl.Items.Refresh();
                GameFpsPresetDetailText.Text = "Modo personalizado: selecione manualmente cada ajuste para o jogo.";
                break;
        }
    }

    private void ApplySessionProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedGameCard is null || GameSettingsPanel.Visibility != Visibility.Visible)
        {
            _toastManager.Show("Selecione um jogo e abra seus detalhes antes de aplicar o perfil.", true);
            return;
        }

        ApplySessionProfileToCurrentGame();
        ApplyGameSettings_Click(sender, e);
    }

    private void ScrollInstalledLeft_Click(object sender, RoutedEventArgs e)
    {
        InstalledGamesScrollViewer?.LineLeft();
        InstalledGamesScrollViewer?.LineLeft();
    }

    private void ScrollInstalledRight_Click(object sender, RoutedEventArgs e)
    {
        InstalledGamesScrollViewer?.LineRight();
        InstalledGamesScrollViewer?.LineRight();
    }

    private void ScrollPopularLeft_Click(object sender, RoutedEventArgs e)
    {
        PopularGamesScrollViewer?.LineLeft();
        PopularGamesScrollViewer?.LineLeft();
    }

    private void ScrollPopularRight_Click(object sender, RoutedEventArgs e)
    {
        PopularGamesScrollViewer?.LineRight();
        PopularGamesScrollViewer?.LineRight();
    }

    private void GameTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string tab) return;
        if (_selectedGameCard?.Id == "FreeFire")
        {
            BuildFreeFirePanel();
            return;
        }

        EnsureCrosshairCatalog();
        GameToolsPanel.Visibility = tab == "Tools" ? Visibility.Visible : Visibility.Collapsed;
        GameOptimizationTabPanel.Visibility = tab == "Optimization" ? Visibility.Visible : Visibility.Collapsed;
        GameOverlayPanel.Visibility = tab == "Overlay" ? Visibility.Visible : Visibility.Collapsed;
        SetGameTabStyle(tab);
    }

    private void BuildFreeFirePanel()
    {
        GameToolsPanel.Visibility = Visibility.Collapsed;
        GameOptimizationTabPanel.Visibility = Visibility.Collapsed;
        GameOverlayPanel.Visibility = Visibility.Collapsed;
        FreeFirePanel.Visibility = Visibility.Visible;

        if (FreeFirePanel.Children.Count > 0)
        {
            UpdateFreeFireTabButtons();
            RenderFreeFireTab();
            return;
        }

        var root = new Grid();
        Panel.SetZIndex(root, 10);
        root.Background = ThemeBrush("ThemeSurface", "#FFFFFFFF");
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(142) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var navigation = new StackPanel();
        var content = new Border
        {
            Background = ThemeBrush("ThemeSurface", "#FFFFFFFF"),
            BorderBrush = ThemeBrush("ThemeBorderSubtle", "#C9D0DC"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(18),
            Margin = new Thickness(10, 0, 0, 0)
        };
        var contentPanel = new StackPanel();
        content.Child = contentPanel;
        root.Children.Add(navigation);
        Grid.SetColumn(content, 1);
        root.Children.Add(content);

        foreach (var tab in new[] { "Mira", "Gráfico", "Sensi", "Emulador", "Desentoppa" })
        {
            var button = new Button
            {
                Content = tab,
                Tag = tab,
                Style = (Style)FindResource(tab == _freeFireTab ? "PrimaryButton" : "SecondaryButton"),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(14, 9, 14, 9),
                Margin = new Thickness(0, 0, 0, 7)
            };
            button.Click += FreeFireTab_Click;
            navigation.Children.Add(button);
        }

        FreeFirePanel.Children.Add(root);
        FreeFirePanel.Tag = contentPanel;
        FreeFirePanel.IsHitTestVisible = true;
        UpdateFreeFireTabButtons();
        RenderFreeFireTab();
    }

    private void UpdateFreeFireTabButtons()
    {
        if (FreeFirePanel.Children.Count == 0 ||
            FreeFirePanel.Children[0] is not Grid root ||
            root.Children.Count == 0 ||
            root.Children[0] is not StackPanel navigation)
        {
            return;
        }

        foreach (var button in navigation.Children.OfType<Button>())
        {
            var isActive = button.Tag is string tab &&
                           tab.Equals(_freeFireTab, StringComparison.OrdinalIgnoreCase);
            button.Style = (Style)FindResource(isActive ? "PrimaryButton" : "SecondaryButton");
            button.Foreground = isActive ? Brushes.White : ThemeBrush("ThemeTextStrong", "#252529");
        }
    }

    private void FreeFireTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tab })
        {
            _freeFireTab = tab;
            BuildFreeFirePanel();
        }
    }

    private void RenderFreeFireTab()
    {
        if (FreeFirePanel.Children.Count == 0 || FreeFirePanel.Tag is not StackPanel content) return;
        content.Children.Clear();
        content.Children.Add(new TextBlock
        {
            Text = $"FREE FIRE · {_freeFireTab.ToUpperInvariant()}",
            Style = (Style)FindResource("SmallLabel"),
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeBrush("ThemeTextMuted", "#777777")
        });

        switch (_freeFireTab)
        {
            case "Mira":
                AddFreeFireDescription(content, "Precisão e mouse fix aplicados no perfil do usuário, sem abrir programas externos.");
                AddFreeFireButton(content, "Aplicar Precision", ApplyFreeFirePrecision);
                AddFreeFireButton(content, "Aplicar Mouse Fix", ApplyFreeFireMouseFix);
                break;
            case "Gráfico":
                AddFreeFireDescription(content, "Perfil gráfico local baseado no arquivo NIP fornecido. Valores são registrados pelo aplicativo para aplicação controlada.");
                AddFreeFireButton(content, "Aplicar perfil NVIDIA", ApplyFreeFireNvidiaProfile);
                break;
            case "Sensi":
                AddFreeFireDescription(content, "Ajuste de sensibilidade salvo localmente para o perfil do Free Fire.");
                var sensi = new Slider { Minimum = 0, Maximum = 200, Value = 100, TickFrequency = 10, IsSnapToTickEnabled = true };
                content.Children.Add(sensi);
                AddFreeFireButton(content, "Salvar sensibilidade", () =>
                {
                    using var key = Registry.CurrentUser.CreateSubKey(@"Software\DlrowOptimizer\FreeFire");
                    key?.SetValue("Sensitivity", (int)sensi.Value, RegistryValueKind.DWord);
                    SetStatus($"Sensibilidade do Free Fire salva em {(int)sensi.Value}.");
                });
                break;
            case "Emulador":
                AddFreeFireDescription(content, "Perfis internos para emuladores compatíveis, sem iniciar ou abrir o emulador.");
                AddFreeFireButton(content, "Aplicar perfil desempenho", () => SaveFreeFireEmulatorProfile("Performance"));
                AddFreeFireButton(content, "Aplicar perfil equilibrado", () => SaveFreeFireEmulatorProfile("Balanced"));
                break;
            case "Desentoppa":
                AddFreeFireDescription(content, "Ative apenas os serviços necessários. A alteração exige privilégios de administrador.");
                foreach (var service in FreeFireServices)
                {
                    var check = new CheckBox { Content = service, IsChecked = true, Foreground = ThemeBrush("ThemeTextMid", "#444444"), Margin = new Thickness(0, 3, 0, 3) };
                    content.Children.Add(check);
                }
                AddFreeFireButton(content, "Ativar serviços selecionados", async () => await EnableFreeFireServicesAsync(content));
                break;
        }
    }

    private static readonly string[] FreeFireServices = { "PcaSvc", "PlugPlay", "DPS", "DiagTrack", "SysMain", "Sysmon", "EventLog", "TPM" };

    private void AddFreeFireDescription(Panel panel, string text) =>
        panel.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("SmallLabel"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 14) });

    private void AddFreeFireButton(Panel panel, string label, Action action)
    {
        var button = new Button { Content = label, Style = (Style)FindResource("PrimaryButton"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(13, 8, 13, 8), Margin = new Thickness(0, 0, 0, 8) };
        button.Click += (_, _) => action();
        panel.Children.Add(button);
    }

    private async void ApplyFreeFirePrecision()
    {
        if (await ApplyFreeFirePrecisionAsync())
            SetStatus("Precision aplicada. Para desfazer, use os ajustes de mouse na página de Hardware.");
    }

    /// <summary>
    /// Aplica a precisão pelo serviço de hardware, que guarda os valores originais
    /// do mouse e permite restaurá-los, em vez de gravar direto no Registro.
    /// </summary>
    private async Task<bool> ApplyFreeFirePrecisionAsync()
    {
        try
        {
            foreach (var item in new[] { HardwareOptimizationItem.MouseAcceleration, HardwareOptimizationItem.MousePointerSpeed })
            {
                var result = await _hardwareService.ApplyAsync(item, true);
                if (result.Success) continue;
                SetStatus(result.Message);
                return false;
            }
            return true;
        }
        catch (Exception exception)
        {
            SetStatus("Falha ao aplicar a precisão do mouse: " + exception.Message);
            return false;
        }
    }

    private async void ApplyFreeFireMouseFix()
    {
        if (!await ApplyFreeFirePrecisionAsync()) return;
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\DlrowOptimizer\FreeFire");
        key?.SetValue("MouseFix", 1, RegistryValueKind.DWord);
        SetStatus("Mouse Fix aplicado. Para desfazer, use os ajustes de mouse na página de Hardware.");
    }

    private void ApplyFreeFireNvidiaProfile()
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\DlrowOptimizer\FreeFire\NvidiaProfile");
        key?.SetValue("TextureFilteringNegativeLodBias", 1, RegistryValueKind.DWord);
        key?.SetValue("TextureFilteringQualitySubstitution", 1, RegistryValueKind.DWord);
        key?.SetValue("TransparencySupersampling", 8, RegistryValueKind.DWord);
        key?.SetValue("NipProfile", "Massinhastorefps.nip", RegistryValueKind.String);
        SetStatus("Perfil NVIDIA registrado no perfil interno do Free Fire.");
    }

    private void SaveFreeFireEmulatorProfile(string profile)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\DlrowOptimizer\FreeFire");
        key?.SetValue("EmulatorProfile", profile, RegistryValueKind.String);
        SetStatus($"Perfil de emulador '{profile}' salvo.");
    }

    private async Task EnableFreeFireServicesAsync(Panel panel)
    {
        var selected = panel.Children.OfType<CheckBox>().Where(check => check.IsChecked == true).Select(check => check.Content?.ToString()).Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();
        foreach (var service in selected)
        {
            var result = await ProcessRunner.RunCommandAsync("sc.exe", $"config \"{service}\" start= auto", elevated: true, timeoutMs: 15000);
            if (result.Success) await ProcessRunner.RunCommandAsync("sc.exe", $"start \"{service}\"", elevated: true, timeoutMs: 15000);
        }
        SetStatus($"Serviços selecionados processados: {selected.Length}.");
    }

    private void SetGameTabStyle(string activeTab)
    {
        GameToolsTabButton.Style = (Style)FindResource(activeTab == "Tools" ? "PrimaryButton" : "SecondaryButton");
        GameOptimizationTabButton.Style = (Style)FindResource(activeTab == "Optimization" ? "PrimaryButton" : "SecondaryButton");
        GameOverlayTabButton.Style = (Style)FindResource(activeTab == "Overlay" ? "PrimaryButton" : "SecondaryButton");
    }

    private void LoadGameOptions(GameCardViewModel card)
    {
        _currentGameOptions = GameOptimizationCatalog.For(card.Id);
        GameOptimizationScopeText.Text = _currentGameOptions.Count == 0
            ? $"Não há ações cadastradas para {card.Name}."
            : $"{_currentGameOptions.Count} opções exclusivas para {card.Name}; o preset seleciona os ajustes de maior impacto com pouca perda visual.";
        GameOptimizationOptionsItemsControl.ItemsSource = _currentGameOptions;
        ApplySessionProfileToCurrentGame();
    }

    private void GameFpsPreset_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not RadioButton radio || radio.IsChecked != true) return;
        GameFpsPresetDetailText.Text = radio.Tag?.ToString() switch
        {
            "Competitive" => "Seleciona todos os ajustes de arquivo e usa valores mais agressivos para reduzir latência e variação de frametime.",
            "Quality" => "Seleciona somente limite, VSync e FPS; preserva resolução, sombras e efeitos visuais.",
            _ => "Seleciona ajustes de maior impacto com valores equilibrados, preservando resolução, nitidez e qualidade visual."
        };
        ApplyGameFpsPreset();
    }

    private GameFpsPreset GetSelectedGamePreset() =>
        GamePresetCompetitiveRadio.IsChecked == true ? GameFpsPreset.Competitive :
        GamePresetQualityRadio.IsChecked == true ? GameFpsPreset.Quality : GameFpsPreset.BalancedFps;

    private static bool ShouldSelectForPreset(GameOptimizationOption option, GameFpsPreset preset)
    {
        if (option.Kind != GameOptionKind.FileSetting) return false;
        if (preset != GameFpsPreset.Quality) return true;
        var id = option.Id;
        return id.Contains("vsync", StringComparison.OrdinalIgnoreCase)
            || id.Contains("frame-limit", StringComparison.OrdinalIgnoreCase)
            || id.Contains("fps-unlimited", StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyGameFpsPreset()
    {
        if (GameOptimizationOptionsItemsControl is null) return;
        var preset = GetSelectedGamePreset();
        foreach (var option in _currentGameOptions) option.IsSelected = ShouldSelectForPreset(option, preset);
        GameOptimizationOptionsItemsControl.Items.Refresh();
    }

    private void OpenGameSettings_Click(object sender, RoutedEventArgs e) => OpenUri("ms-settings:gaming-gamebar");

    private void EnsureCrosshairCatalog()
    {
        if (CrosshairItemsControl is null) return;
        if (CrosshairItemsControl.ItemsSource is null) CrosshairItemsControl.ItemsSource = CrosshairCatalog.All;
        CrosshairSelectedText.Text = $"Selecionada: {_selectedCrosshair.Name} · {_selectedCrosshair.Description}";
    }

    private void CrosshairSelect_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string id) return;
        var selected = CrosshairCatalog.All.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (selected is null) return;
        _selectedCrosshair = selected;
        CrosshairSelectedText.Text = $"Selecionada: {selected.Name} · {selected.Description}";
        if (_crosshairOverlay is { IsVisible: true }) _crosshairOverlay.ApplyStyle(selected);
        CrosshairStatusText.Text = _crosshairOverlay is { IsVisible: true }
            ? $"Mira ativa: {selected.Name}."
            : $"Pronta para ativar: {selected.Name}.";
    }

    private void CrosshairToggle_Click(object sender, RoutedEventArgs e)
    {
        EnsureCrosshairCatalog();
        if (_crosshairOverlay is { IsVisible: true })
        {
            _crosshairOverlay.Close();
            _crosshairOverlay = null;
            CrosshairToggleButton.Content = "Ativar mira selecionada";
            CrosshairStatusText.Text = "Mira desligada.";
            return;
        }

        try
        {
            _crosshairOverlay = new CrosshairOverlayWindow(_selectedCrosshair);
            _crosshairOverlay.Closed += (_, _) =>
            {
                _crosshairOverlay = null;
                CrosshairToggleButton.Content = "Ativar mira selecionada";
                CrosshairStatusText.Text = "Mira desligada.";
            };
            _crosshairOverlay.Show();
            _crosshairOverlay.Topmost = true;
            CrosshairToggleButton.Content = "Desativar mira";
            CrosshairStatusText.Text = $"Mira ativa: {_selectedCrosshair.Name}. Exibida no centro da tela.";
        }
        catch (Exception exception)
        {
            _crosshairOverlay?.Close();
            _crosshairOverlay = null;
            CrosshairStatusText.Text = "Não foi possível carregar a mira.";
            _toastManager.Show($"Não foi possível ativar a mira: {exception.Message}", true);
        }
    }

    private async void RevertGameSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedGameCard is null) return;
        GameRevertAllButton.IsEnabled = false;
        try
        {
            var result = await _gameOptimizationService.RestoreAsync(_selectedGameCard.Id);
            GameOptimizationStatusText.Text = result.Message;
            _toastManager.Show(result.Message, !result.Success);
            await RefreshGamesAsync();
        }
        catch (Exception exception)
        {
            GameOptimizationStatusText.Text = $"Falha ao restaurar: {exception.Message}";
            _toastManager.Show($"Falha ao restaurar o backup: {exception.Message}", true);
        }
        finally { GameRevertAllButton.IsEnabled = true; }
    }

    private async void ApplyGameSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedGameCard is null) return;
        var selected = _currentGameOptions.Where(option => option.IsSelected).ToArray();
        if (selected.Length == 0 && GamePriorityCheckBox.IsChecked != true)
        {
            _toastManager.Show("Selecione pelo menos uma opção específica antes de aplicar.", true);
            return;
        }
        GameSettingsApplyButton.IsEnabled = false;
        try
        {
            var running = await _gameLibraryService.IsRunningAsync(_selectedGameCard.Id);
            if (!running)
            {
                GameSettingsAvailabilityText.Text = "Abra o jogo para confirmar a aplicação das opções específicas.";
                GameSettingsAvailabilityText.Foreground = ThemeBrush("WarningBrush", "#B77A1E");
                _toastManager.Show("Abra o jogo para confirmar as otimizações com o processo aberto.", true);
                return;
            }
            var fileOptionIds = selected.Where(option => option.Kind == GameOptionKind.FileSetting).Select(option => option.Id).ToArray();
            var preset = GetSelectedGamePreset();
            var fileResult = await _gameOptimizationService.ApplyAsync(_selectedGameCard.Id, fileOptionIds, preset);
            var boosted = GamePriorityCheckBox.IsChecked == true ? await _gameLibraryService.BoostAsync(_selectedGameCard.Id) : 0;
            var selectedNames = selected.Length == 0 ? "prioridade de processo" : string.Join(", ", selected.Select(option => option.Title));
            var message = fileResult.Success
                ? $"Opções aplicadas em {_selectedGameCard.Name}: {selectedNames}. {boosted} processo(s) receberam prioridade segura AboveNormal. {fileResult.Message}"
                : $"Nenhuma alteração de arquivo aplicada em {_selectedGameCard.Name}: {fileResult.Message}. Prioridade: {boosted} processo(s).";
            GameOptimizationStatusText.Text = message;
            _toastManager.Show(message, !fileResult.Success && boosted == 0);
            GameRevertAllButton.IsEnabled = true;
            await RefreshGamesAsync();
        }
        catch (Exception exception)
        {
            GameOptimizationStatusText.Text = $"Não foi possível aplicar as opções: {exception.Message}";
            _toastManager.Show($"Não foi possível aplicar as opções de { _selectedGameCard.Name}: {exception.Message}", true);
        }
        finally
        {
            if (_selectedGameCard is not null) GameSettingsApplyButton.IsEnabled = _selectedGameCard.CanConfigure;
        }
    }
}
