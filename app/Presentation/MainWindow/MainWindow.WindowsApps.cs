using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DlrowOptimizer;

/// <summary>
/// Módulo Debloat: programas instalados, inicialização, serviços e pacotes opcionais
/// do Windows. As listas são descobertas no computador; a UI não usa dados simulados.
/// </summary>
public partial class MainWindow
{
    private IReadOnlyList<DebloatAppItem> _installedProgramItems = Array.Empty<DebloatAppItem>();
    private IReadOnlyList<DebloatAppItem> _defaultDebloatItems = Array.Empty<DebloatAppItem>();
    private IReadOnlyList<StartupItem> _startupItems = Array.Empty<StartupItem>();
    private IReadOnlyList<WindowsServiceItem> _serviceItems = Array.Empty<WindowsServiceItem>();
    private string _activeDebloatTab = "Apps";
    private bool _debloatOperationInProgress;
    private bool _synchronizingDebloatUi;

    private async Task RefreshDebloatAsync()
    {
        if (!IsLoaded) return;
        try
        {
            DebloatLoadingSpinner.Visibility = Visibility.Visible;
            DebloatStatusText.Text = "Lendo aplicativos, inicialização e serviços do Windows...";
            var installedTask = _installedProgramService.ReadAsync();
            var defaultTask = _windowsAppsService.ReadStateAsync();
            var startupTask = _startupService.ReadAsync();
            var serviceTask = _windowsServiceService.ReadAsync();
            await Task.WhenAll(installedTask, defaultTask, startupTask, serviceTask);

            _installedProgramItems = await installedTask;
            _startupItems = await startupTask;
            _serviceItems = await serviceTask;
            var defaultStates = await defaultTask;
            _defaultDebloatItems = WindowsAppsService.Definitions.Select(definition =>
            {
                var state = defaultStates.FirstOrDefault(item => item.Id == definition.Id);
                var installed = state?.Installed == true;
                return new DebloatAppItem
                {
                    Id = definition.Id,
                    Name = definition.DisplayName,
                    Detail = definition.Id == "EdgeSuggestions"
                        ? "Desativa sugestões e conteúdo promocional; o navegador Edge não é removido."
                        : definition.PackagePattern,
                    Status = installed ? "Encontrado e pronto para remoção" : "Não instalado / não encontrado",
                    IsSelected = false,
                    IsWindowsPackage = true,
                    CanUninstall = installed
                };
            }).ToList();

            ApplyDebloatFilters();
            DebloatStatusText.Text = $"{_installedProgramItems.Count} aplicativos · {_startupItems.Count} inicializações · {_serviceItems.Count} serviços · {_defaultDebloatItems.Count} opções padrão.";
        }
        catch (Exception exception)
        {
            DebloatStatusText.Text = $"Não foi possível consultar o Windows: {exception.Message}";
            _toastManager.Show("A leitura do Debloat falhou. Nenhuma alteração foi feita.", true);
        }
        finally
        {
            DebloatLoadingSpinner.Visibility = Visibility.Collapsed;
        }
    }

    private async void RefreshDebloat_Click(object sender, RoutedEventArgs e) => await RefreshDebloatAsync();

    private void DebloatTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tab }) SetDebloatTab(tab);
    }

    private void SetDebloatTab(string tab)
    {
        _activeDebloatTab = tab;
        DebloatAppsPanel.Visibility = tab == "Apps" ? Visibility.Visible : Visibility.Collapsed;
        DebloatStartupPanel.Visibility = tab == "Startup" ? Visibility.Visible : Visibility.Collapsed;
        DebloatServicesPanel.Visibility = tab == "Services" ? Visibility.Visible : Visibility.Collapsed;
        DebloatDefaultsPanel.Visibility = tab == "Defaults" ? Visibility.Visible : Visibility.Collapsed;
        SetDebloatTabStyle(DebloatAppsTabButton, tab == "Apps");
        SetDebloatTabStyle(DebloatStartupTabButton, tab == "Startup");
        SetDebloatTabStyle(DebloatServicesTabButton, tab == "Services");
        SetDebloatTabStyle(DebloatDefaultsTabButton, tab == "Defaults");
    }

    private void SetDebloatTabStyle(Button button, bool selected)
    {
        button.Style = (Style)FindResource(selected ? "TabButtonActive" : "TabButton");
    }

    private void DebloatAppsSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyDebloatFilters();
    private void StartupSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyDebloatFilters();
    private void ServiceSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyDebloatFilters();

    private void ApplyDebloatFilters()
    {
        var appsQuery = DebloatAppsSearchBox?.Text.Trim() ?? string.Empty;
        var startupQuery = StartupSearchBox?.Text.Trim() ?? string.Empty;
        var serviceQuery = ServiceSearchBox?.Text.Trim() ?? string.Empty;

        DebloatAppsItemsControl.ItemsSource = _installedProgramItems.Where(item => Matches(item, appsQuery)).ToList();
        DebloatStartupItemsControl.ItemsSource = _startupItems.Where(item => Matches(item, startupQuery)).ToList();
        DebloatServicesItemsControl.ItemsSource = _serviceItems.Where(item => Matches(item, serviceQuery)).ToList();
        DebloatDefaultItemsControl.ItemsSource = _defaultDebloatItems;
    }

    private static bool Matches(DebloatItemBase item, string query) =>
        string.IsNullOrWhiteSpace(query)
        || item.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || item.Detail.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || item.Status.Contains(query, StringComparison.CurrentCultureIgnoreCase);

    private async void UninstallInstalledApps_Click(object sender, RoutedEventArgs e)
    {
        if (_debloatOperationInProgress) return;
        var selected = _installedProgramItems.Where(item => item.IsSelected && item.CanUninstall).ToList();
        if (selected.Count == 0)
        {
            _toastManager.Show("Selecione pelo menos um aplicativo instalado.", true);
            return;
        }

        var confirmation = MessageBox.Show(
            $"O Windows abrirá o desinstalador registrado de {selected.Count} aplicativo(s). Continuar?",
            "Confirmar desinstalação",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes) return;

        _debloatOperationInProgress = true;
        DebloatLoadingSpinner.Visibility = Visibility.Visible;
        DebloatStatusText.Text = "Executando desinstaladores oficiais...";
        try
        {
            foreach (var item in selected)
            {
                var result = await _installedProgramService.UninstallAsync(item);
                _toastManager.Show(result.Message, !result.Success);
            }
            await RefreshDebloatAsync();
        }
        finally
        {
            _debloatOperationInProgress = false;
            DebloatLoadingSpinner.Visibility = Visibility.Collapsed;
        }
    }

    private async void RemoveDefaultDebloat_Click(object sender, RoutedEventArgs e)
    {
        if (_debloatOperationInProgress) return;
        var selected = _defaultDebloatItems.Where(item => item.IsSelected && item.CanUninstall).ToList();
        if (selected.Count == 0)
        {
            _toastManager.Show("Selecione pelo menos um pacote padrão instalado.", true);
            return;
        }

        var confirmation = MessageBox.Show(
            $"Remover {selected.Count} pacote(s) opcional(is) do Windows para o usuário atual e do provisionamento?\n\nEdge não será desinstalado; somente sugestões são desativadas.",
            "Confirmar Debloat",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes) return;

        _debloatOperationInProgress = true;
        DebloatLoadingSpinner.Visibility = Visibility.Visible;
        DebloatStatusText.Text = "Removendo pacotes padrão selecionados...";
        try
        {
            foreach (var item in selected)
            {
                var result = await _windowsAppsService.RemoveAsync(item.Id);
                _toastManager.Show(result.Message, !result.Success);
            }
            await RefreshDebloatAsync();
        }
        finally
        {
            _debloatOperationInProgress = false;
            DebloatLoadingSpinner.Visibility = Visibility.Collapsed;
        }
    }

    private async void StartupToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_synchronizingDebloatUi || _debloatOperationInProgress || sender is not ToggleButton toggle || toggle.DataContext is not StartupItem item) return;
        var requested = toggle.IsChecked == true;
        _debloatOperationInProgress = true;
        var result = await _startupService.SetEnabledAsync(item, requested);
        if (!result.Success)
        {
            _synchronizingDebloatUi = true;
            item.Enabled = !requested;
            _synchronizingDebloatUi = false;
        }
        _toastManager.Show(result.Detail.Length > 0 ? $"{result.Message} {result.Detail}" : result.Message, !result.Success);
        DebloatStatusText.Text = result.Message;
        _debloatOperationInProgress = false;
        await RefreshDebloatAsync();
    }

    private async void ServiceToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_synchronizingDebloatUi || _debloatOperationInProgress || sender is not ToggleButton toggle || toggle.DataContext is not WindowsServiceItem item) return;
        var requested = toggle.IsChecked == true;
        _debloatOperationInProgress = true;
        var result = await _windowsServiceService.SetEnabledAsync(item, requested);
        if (!result.Success)
        {
            _synchronizingDebloatUi = true;
            item.Enabled = !requested;
            _synchronizingDebloatUi = false;
        }
        _toastManager.Show(result.Detail.Length > 0 ? $"{result.Message} {result.Detail}" : result.Message, !result.Success);
        DebloatStatusText.Text = result.Message;
        _debloatOperationInProgress = false;
        await RefreshDebloatAsync();
    }
}
