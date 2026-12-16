using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using DlrowOptimizer.Presentation.Views;
using DlrowOptimizer.Presentation.ViewModels;
using System.Windows.Media.Animation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace DlrowOptimizer;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _metricsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly SystemStateInspector _stateInspector = new();
    private readonly OptimizationService _optimizationService = new();
    private readonly OptimizationController _optimizationController = new();
    private readonly SystemTelemetryService _telemetryService = new();
    private readonly NetworkService _networkService = new();
    private readonly HardwareOptimizationService _hardwareService = new();
    private readonly AdvancedHardwareService _advancedHardwareService = new();
    private readonly HardwareDetector _hardwareDetector = new();
    private readonly GpuOptimizationService _gpuOptimizationService = new();
    private readonly HardwareTelemetryService _hardwareTelemetryService = new();
    private readonly ToastManager _toastManager = new();
    private readonly PowerPlanService _powerPlanService = new();
    private readonly RepairService _repairService = new();
    private readonly WindowsAppsService _windowsAppsService = new();
    private readonly InstalledProgramService _installedProgramService = new();
    private readonly StartupService _startupService = new();
    private readonly WindowsServiceService _windowsServiceService = new();
    private readonly CustomizationController _customizationController = new();
    private readonly HashSet<string> _unavailableOptimizationOptions = new(StringComparer.OrdinalIgnoreCase);
    private readonly CleanupService _cleanupService = new();

    private readonly MemoryService _memoryService = new();
    private readonly DynamicGameWatcherService _gameWatcherService = DynamicGameWatcherService.Instance;
    private bool _isFullScreen;
    private WindowState _windowStateBeforeFullScreen = WindowState.Normal;
    private bool _sidebarExpanded;
    private double _sidebarTargetWidth = 230;
    private DispatcherTimer? _sidebarAnimationTimer;
    private string _currentPage = nameof(HomePage);

    public MainWindow()
    {
        InitializeComponent();
        // A geometria da moldura é centralizada em ApplyWindowFrameGeometry
        // para evitar aplicações duplicadas e regiões nativas com dimensões divergentes.
        DataContext = new MainWindowViewModel();
        var biosView = new BiosView();
        biosView.OpenUefiSettingsRequested += BiosView_OpenUefiSettingsRequested;
        BiosPage.Content = biosView;
        InitializeOptimizationControllerControls();
        BuildOptimizationExtendedUi();
        InitializeProEngineeringModule();
        _ = LoadHardwareProfileAsync();
        _ = RefreshPowerPlanAsync();
        _metricsTimer.Tick += async (_, _) => await RefreshMetricsAsync();
        _gamesRefreshTimer.Tick += async (_, _) => await RefreshGamesAsync();
        Closed += (_, _) =>
        {
            _gamesRefreshTimer.Stop();
            _gameWatcherService.Stop();
            _telemetryService.Dispose();
            _hardwareTelemetryService.Dispose();
        };
        GameCardsItemsControl.ItemsSource = _gameCards;
        ToastHost.ItemsSource = _toastManager.Items;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyWindowFrameGeometry();
        _lastCpuTime = Process.GetCurrentProcess().TotalProcessorTime;
        _lastCpuSample = DateTime.UtcNow;
        ProfileUserNameText.Text = Environment.UserName;
        ProfileComputerNameText.Text = Environment.MachineName;
        ProfileInitialText.Text = string.IsNullOrWhiteSpace(Environment.UserName) ? "A" : Environment.UserName[..1].ToUpperInvariant();
        SetSidebarExpanded(false);
        UpdateActiveNavigation(_currentPage);
        UpdateSessionProfileButtons();

        try
        {
            await UpdateSystemLabelsAsync();
            await RefreshMetricsAsync();
            _unavailableOptimizationOptions.UnionWith(await UnavailableFeatureStore.LoadAsync());
            await RefreshOptimizationStateAsync();
            // A contagem da tela inicial soma as duas leituras; sem esta, o número mudava
            // sozinho na primeira visita a Otimizações.
            await RefreshOptimizationControllerStateAsync();
            MarkHomeStateRead();
            await RefreshCustomizationStateAsync();
            await RefreshHardwareStateAsync();
        }
        catch (Exception exception)
        {
            AppLogger.Error("Falha durante a inicialização da janela principal.", exception);
            SetStatus("Algumas informações não puderam ser carregadas na abertura.");
            _toastManager.Show("O painel abriu, mas algumas informações não puderam ser carregadas. Consulte Diagnóstico.", true);
        }
        finally
        {
            MarkHomeStateRead();
            // Mantém as métricas ativas mesmo quando uma consulta inicial falha.
            if (!_metricsTimer.IsEnabled) _metricsTimer.Start();
        }
    }

    private void BiosView_OpenUefiSettingsRequested(object? sender, EventArgs e) => OpenUri("ms-settings:recovery");

    private void OpenTikTok_Click(object sender, RoutedEventArgs e) => OpenUri("https://www.tiktok.com/@dlrow.detrevni");

    private void OpenDiscord_Click(object sender, RoutedEventArgs e) => OpenUri("https://discord.gg/AKmnVr7EWu");

    private void Sidebar_MouseEnter(object sender, MouseEventArgs e) => SetSidebarExpanded(true);

    // Mantém o comportamento original: expandir ao entrar e recolher ao sair.
    private void Sidebar_MouseLeave(object sender, MouseEventArgs e) => SetSidebarExpanded(false);

    private void WindowRoot_MouseMove(object sender, MouseEventArgs e)
    {
        ParticleBackground?.SetCursorPosition(e.GetPosition(ParticleBackground));
    }

    private void WindowRoot_MouseLeave(object sender, MouseEventArgs e)
    {
        ParticleBackground?.ResetCursorPosition();
    }

    private void SetSidebarExpanded(bool expanded)
    {
        _sidebarExpanded = expanded;
        _sidebarTargetWidth = expanded ? 230 : 74;
        SidebarShell.Width = expanded ? 230 : 64;
        foreach (var nav in FindVisualChildren<Button>(SidebarPanel).Where(button => button.Tag is string)) nav.HorizontalContentAlignment = expanded ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        foreach (var label in FindVisualChildren<FrameworkElement>(SidebarPanel).Where(element => Equals(element.Tag, "SidebarLabel")))
        {
            label.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            label.Opacity = expanded ? 1 : 0;
        }
        _sidebarAnimationTimer?.Stop();
        _sidebarAnimationTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _sidebarAnimationTimer.Tick += (_, _) =>
        {
            var current = SidebarColumn.Width.Value;
            var delta = (_sidebarTargetWidth - current) * 0.28;
            if (Math.Abs(_sidebarTargetWidth - current) < 1)
            {
                SidebarColumn.Width = new GridLength(_sidebarTargetWidth);
                _sidebarAnimationTimer?.Stop();
                return;
            }
            SidebarColumn.Width = new GridLength(current + delta);
        };
        _sidebarAnimationTimer.Start();
    }

    private async void NavButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string pageName) return;
        await SwitchPageAsync(pageName);
    }

    private async void ComponentSubnav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string pageName })
            await SwitchPageAsync(pageName);
    }

    private async Task SwitchPageAsync(string pageName)
    {
        var pages = new Dictionary<string, UIElement>
        {
            [nameof(HomePage)] = HomePage,
            [nameof(BiosPage)] = BiosPage,
            [nameof(ComponentsPage)] = ComponentsPage,
            [nameof(GpuPage)] = GpuPage,
            [nameof(GamesPage)] = GamesPage,
            [nameof(ProEngineeringPage)] = ProEngineeringPage,
            [nameof(OptimizationPage)] = OptimizationPage,
            [nameof(EnergyPage)] = EnergyPage,
            [nameof(InputPage)] = InputPage,
            [nameof(ProcessorPage)] = ProcessorPage,
            [nameof(MemoryPage)] = MemoryPage,
            [nameof(NetworkPage)] = NetworkPage,
            [nameof(RepairPage)] = RepairPage,
            [nameof(DiagnosticsPage)] = DiagnosticsPage,
            [nameof(SettingsPage)] = SettingsPage,
            [nameof(PostInstallPage)] = PostInstallPage,
            [nameof(WindowsAppsPage)] = WindowsAppsPage,
            [nameof(StoragePage)] = StoragePage
        };
        if (!pages.TryGetValue(pageName, out var selected)) return;
        foreach (var page in pages.Values) page.Visibility = Visibility.Collapsed;

        selected.Visibility = Visibility.Visible;
        if (pageName != nameof(GamesPage)) _gamesRefreshTimer.Stop();
        if (SystemParameters.ClientAreaAnimation)
        {
            var transform = selected.RenderTransform as TranslateTransform ?? new TranslateTransform();
            selected.RenderTransform = transform;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            selected.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        }
        else
        {
            selected.BeginAnimation(UIElement.OpacityProperty, null);
            selected.Opacity = 1;
        }
        FindVisualChild<ScrollViewer>(selected)?.ScrollToTop();
        _currentPage = pageName;
        UpdateActiveNavigation(pageName);
        // O rodapé guarda o resultado da última ação; ao trocar de tela ele deixa de valer.
        StatusText.Text = string.Empty;

        // A consulta do Windows nunca pode bloquear a troca de página ou deixar os controles inutilizáveis.
        if (pageName == nameof(HomePage))
        {
            _ = RefreshPowerPlanAsync();
        }
        else if (pageName == nameof(PostInstallPage))
        {
            UpdatePostInstallSummary();
        }
        else if (pageName == nameof(DiagnosticsPage))
        {
            ShowDiagnosticBaselineStatus();
            _ = RefreshPowerPlanAsync();
        }
        else if (pageName == nameof(ComponentsPage))
        {
            ComponentsCpuNameText.Text = "Consultando...";
            ComponentsGpuNameText.Text = "Consultando...";
            ComponentsMemoryText.Text = "Consultando...";
            ComponentsStorageText.Text = "Consultando...";
            ComponentsCpuStatusText.Text = "Verificando";
            ComponentsGpuStatusText.Text = "Verificando";
            ComponentsMemoryStatusText.Text = "Verificando";
            ComponentsStorageStatusText.Text = "Verificando";
            _ = RefreshComponentsOverviewAsync();
        }
        else if (pageName == nameof(OptimizationPage))
        {
            OptimizationStateHeadline.Text = "Atualizando estado do Windows...";
            _ = RefreshOptimizationStateAsync();
            _ = RefreshOptimizationControllerStateAsync();
        }
        else if (pageName == nameof(EnergyPage))
        {
            _ = RefreshPowerPlansAsync();
        }
        else if (pageName is nameof(ProcessorPage) or nameof(InputPage))
        {
            _ = RefreshHardwareStateAsync();
        }
        else if (pageName == nameof(GpuPage))
        {
            _ = RefreshGpuStateAsync();
        }
        else if (pageName == nameof(GamesPage))
        {
            if (!_gamesRefreshTimer.IsEnabled) _gamesRefreshTimer.Start();
            _ = RefreshGamesAsync();
        }
        else if (pageName == nameof(WindowsAppsPage))
        {
            _ = RefreshDebloatAsync();
        }
        else if (pageName == nameof(MemoryPage))
        {
            _ = RefreshMemoryStateAsync();
        }
        else if (pageName == nameof(NetworkPage))
        {
            _ = RefreshNetworkStateAsync();
        }
        else if (pageName == nameof(StoragePage))
        {
            _ = RefreshStorageStatusAsync();
        }
        else if (pageName == nameof(SettingsPage))
        {
            _ = ShowSettingsPageAsync();
        }
        else if (pageName == nameof(ProEngineeringPage))
        {
            _ = RefreshMsiDevicesAsync();
        }
        await Task.CompletedTask;
    }

    private void UpdateActiveNavigation(string pageName)
    {
        var selectedBrush = ResolveThemeBrush("ThemeSelected", Color.FromRgb(40, 42, 51));
        var markerBrush = ResolveThemeBrush("ThemeAccent", Color.FromRgb(174, 185, 255));
        var activeText = ResolveThemeBrush("ThemeTextStrong", Color.FromRgb(238, 239, 243));
        foreach (var nav in FindVisualChildren<Button>(SidebarPanel).Where(b => b.Tag is string tag && tag.EndsWith("Page", StringComparison.Ordinal)))
        {
            var isComponentPage = pageName is nameof(ComponentsPage) or nameof(GpuPage) or nameof(MemoryPage) or nameof(ProcessorPage) or nameof(InputPage) or nameof(StoragePage);
            var isActive = Equals(nav.Tag, pageName) || (isComponentPage && Equals(nav.Tag, nameof(ComponentsPage)));
            if (isActive)
            {
                nav.Background = selectedBrush;
                nav.BorderBrush = markerBrush;
                nav.Foreground = activeText;
            }
            else
            {
                // Sem valor local, o estilo volta a mandar: texto apagado e realce no hover.
                nav.ClearValue(Control.BackgroundProperty);
                nav.ClearValue(Control.BorderBrushProperty);
                nav.ClearValue(Control.ForegroundProperty);
            }
            nav.HorizontalContentAlignment = _sidebarExpanded ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        }
    }

    /// <summary>
    /// Sobe pela árvore lógica. Serve no construtor, quando o conteúdo de um ContentControl
    /// ainda não tem pai visual.
    /// </summary>
    private static T? FindLogicalAncestor<T>(DependencyObject child) where T : DependencyObject
    {
        for (var parent = LogicalTreeHelper.GetParent(child); parent is not null; parent = LogicalTreeHelper.GetParent(parent))
        {
            if (parent is T match) return match;
        }
        return null;
    }

    /// <summary>Primeiro descendente do tipo pedido, em ordem de documento, pela árvore lógica.</summary>
    private static T? FindLogicalDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is T match) return match;
            if (FindLogicalDescendant<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) return match;
            var nested = FindVisualChild<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (HoldCloseForRepair())
        {
            e.Cancel = true;
            return;
        }

        _gamesRefreshTimer.Stop();
        _crosshairOverlay?.Close();
        _crosshairOverlay = null;
    }

    private void SetBusy(bool busy, string status)
    {
        StatusText.Text = status;
        // O processamento pesado ocorre nos serviços assíncronos; não prendemos a navegação nem exibimos o cursor azul de espera.
        Mouse.OverrideCursor = null;
    }

    private void SetStatus(string status)
    {
        StatusText.Text = status;
        LastActionDetail.Text = status;
    }

    private async Task RunCommandAsync(string fileName, string arguments, bool elevated)
    {
        try
        {
            var result = await ProcessRunner.RunCommandAsync(fileName, arguments, elevated, timeoutMs: 60_000);
            if (result.Success) return;
            SetStatus(result.FriendlyMessage);
            _toastManager.Show(result.FriendlyMessage, true);
        }
        catch (Exception exception)
        {
            SetStatus($"Falha ao executar {fileName}: {exception.Message}");
            _toastManager.Show("A ação não pôde ser concluída.", true);
        }
    }

    private async Task<bool> RunPowerShellAsync(string command, bool elevated, int timeoutMs = 60_000)
    {
        var result = await ProcessRunner.RunPowerShellAsync(command, elevated, timeoutMs);
        if (result.Success) return true;
        SetStatus(result.FriendlyMessage);
        _toastManager.Show(result.FriendlyMessage, true);
        return false;
    }

    /// <summary>
    /// Linha que abre uma tela do Windows. O destino vem em Tag: um endereço <c>ms-settings:</c>,
    /// um painel como <c>ncpa.cpl</c> ou um programa seguido dos argumentos dele.
    /// </summary>
    private void OpenWindowsTool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string target }) return;
        var separator = target.IndexOf(' ');
        if (separator < 0) OpenUri(target);
        else OpenUri(target[..separator], target[(separator + 1)..]);
    }

    /// <summary>
    /// Abre um endereço, um arquivo ou um programa pelo shell do Windows. Os argumentos vão
    /// separados: com o shell, o primeiro campo inteiro é tratado como o nome do arquivo.
    /// </summary>
    private void OpenUri(string target, string arguments = "")
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target, arguments) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            SetStatus($"Não foi possível abrir o recurso: {exception.Message}");
            _toastManager.Show("Não foi possível abrir o recurso solicitado.", true);
        }
    }

    private void WindowDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || WindowState == WindowState.Maximized) return;
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    private void WindowRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyWindowFrameGeometry();
    }

    // Um único ponto controla a moldura WPF e a região nativa do HWND.
    // Isso impede que maximizar/restaurar ou redimensionar deixe uma camada
    // quadrada aparecendo atrás da borda arredondada.
    private void ApplyWindowFrameGeometry()
    {
        if (!IsLoaded || WindowRoot is null || ActualWidth <= 0 || ActualHeight <= 0) return;

        var maximized = WindowState == WindowState.Maximized;
        WindowRoot.Margin = maximized ? new Thickness(0) : new Thickness(8);
        WindowRoot.CornerRadius = new CornerRadius(maximized ? 0 : 12);
        WindowRoot.ClipToBounds = true;

        if (maximized)
        {
            WindowRoot.Clip = null;
            ClearNativeWindowRegion();
            return;
        }

        ApplyRoundedContentClip();
        ApplyRoundedWindowRegion();
    }

    private void ApplyRoundedContentClip()
    {
        if (WindowRoot is null || WindowRoot.ActualWidth <= 0 || WindowRoot.ActualHeight <= 0) return;
        const double radius = 12;
        WindowRoot.Clip = new RectangleGeometry(
            new Rect(0, 0, WindowRoot.ActualWidth, WindowRoot.ActualHeight), radius, radius);
    }

    private void ApplyRoundedWindowRegion()
    {
        if (!IsLoaded || WindowState == WindowState.Maximized || ActualWidth <= 0 || ActualHeight <= 0) return;
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;

            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            // A região é do HWND inteiro, não do Border interno (que tem margem 8).
            // Raio externo = margem 8 + raio interno 12 = 20 DIP.
            var width = Math.Max(1, (int)Math.Ceiling(ActualWidth * dpi));
            var height = Math.Max(1, (int)Math.Ceiling(ActualHeight * dpi));
            var cornerDiameter = Math.Max(2, (int)Math.Ceiling(40 * dpi));
            var region = CreateRoundRectRgn(0, 0, width, height, cornerDiameter, cornerDiameter);
            if (region == IntPtr.Zero)
            {
                Trace.WriteLine($"[aetheris] CreateRoundRectRgn falhou: {Marshal.GetLastWin32Error()}");
                return;
            }

            if (SetWindowRgn(handle, region, true) == 0)
            {
                var error = Marshal.GetLastWin32Error();
                DeleteObject(region);
                Trace.WriteLine($"[aetheris] SetWindowRgn falhou: {error}");
            }
            // Em caso de sucesso, a propriedade da região passa para o Windows.
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[aetheris] Falha ao sincronizar a moldura: {exception.Message}");
        }
    }

    private void ClearNativeWindowRegion()
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero && SetWindowRgn(handle, IntPtr.Zero, true) == 0)
                Trace.WriteLine($"[aetheris] Não foi possível limpar a região nativa: {Marshal.GetLastWin32Error()}");
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[aetheris] Falha ao limpar a região nativa: {exception.Message}");
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            ToggleFullScreen();
            e.Handled = true;
        }
        else if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control && !RiskOverlay.IsVisible)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
    }

    private void ToggleFullScreen()
    {
        if (!_isFullScreen)
        {
            _windowStateBeforeFullScreen = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            _isFullScreen = true;
            WindowState = WindowState.Maximized;
            _toastManager.Show("Tela cheia ativada. Pressione F11 para sair.");
            return;
        }

        _isFullScreen = false;
        WindowState = _windowStateBeforeFullScreen == WindowState.Minimized ? WindowState.Normal : _windowStateBeforeFullScreen;
        _toastManager.Show("Tela cheia desativada.");
    }

    private void ToggleWindowState_Click(object sender, RoutedEventArgs e)
    {
        if (_isFullScreen)
        {
            ToggleFullScreen();
            return;
        }
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        UpdateWindowStateButtonVisual();
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        UpdateWindowStateButtonVisual();
        ApplyWindowFrameGeometry();
    }

    private void UpdateWindowStateButtonVisual()
    {
        if (WindowStateButton is null) return;
        var maximized = WindowState == WindowState.Maximized;
        WindowStateButton.Content = maximized ? "\uE923" : "\uE922";
        WindowStateButton.ToolTip = maximized ? "Restaurar janela" : "Maximizar janela";
    }

    private Brush ResolveThemeBrush(string key, Color fallback) => TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject dependencyObject) where T : DependencyObject
    {
        if (dependencyObject is null) yield break;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(dependencyObject); i++)
        {
            var child = VisualTreeHelper.GetChild(dependencyObject, i);
            if (child is T typedChild) yield return typedChild;
            foreach (var descendant in FindVisualChildren<T>(child)) yield return descendant;
        }
    }

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysicalMemory;
        public ulong AvailablePhysicalMemory;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }
}
