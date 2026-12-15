using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using DlrowOptimizer.Presentation.Views;
using DlrowOptimizer.Presentation.ViewModels;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using System.Management;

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
        OptimizationModernPanel.Margin = new Thickness(0, 42, 0, 0);
        BuildRepairCatalogUi();
        BuildDiagnosticReportUi();
        Loaded += (_, _) => ShinyButtonBehavior.AttachToVisualTree(this);
        InitializeOptimizationControllerControls();
        BuildOptimizationExtendedUi();
        InitializeProEngineeringModule();
        _ = LoadHardwareProfileAsync();
        _ = RefreshPowerPlanAsync();
        _metricsTimer.Tick += async (_, _) => await RefreshMetricsAsync();
        _gamesRefreshTimer.Tick += async (_, _) => await RefreshGamesAsync();
        Closing += (_, _) =>
        {
            _gamesRefreshTimer.Stop();
            _gameWatcherService.Stop();
            SystemLatencyMonitorService.LockTimerResolution(false);
        };
        Closed += (_, _) =>
        {
            _gamesRefreshTimer.Stop();
            _gameWatcherService.Stop();
            SystemLatencyMonitorService.LockTimerResolution(false);
            _telemetryService.Dispose();
            _hardwareTelemetryService.Dispose();
        };
        BuildSearchIndex();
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
        ProfileInitialText.Text = string.IsNullOrWhiteSpace(Environment.UserName) ? "D" : Environment.UserName[..1].ToUpperInvariant();
        SetSidebarExpanded(false);
        UpdateActiveNavigation(_currentPage);
        UpdateSessionProfileButtons();

        try
        {
            await UpdateSystemLabelsAsync();
            await RefreshMetricsAsync();
            _unavailableOptimizationOptions.UnionWith(await UnavailableFeatureStore.LoadAsync());
            await RefreshOptimizationStateAsync();
            await RefreshCustomizationStateAsync();
            await RefreshHardwareStateAsync();
            await RefreshAdvancedHardwareStateAsync();
        }
        catch (Exception exception)
        {
            AppLogger.Error("Falha durante a inicialização da janela principal.", exception);
            SetStatus("Inicialização parcial — algumas informações podem estar indisponíveis.");
            _toastManager.Show("O painel abriu, mas algumas informações não puderam ser carregadas. Consulte Diagnóstico.", true);
        }
        finally
        {
            // Mantém as métricas ativas mesmo quando uma consulta inicial falha.
            if (!_metricsTimer.IsEnabled) _metricsTimer.Start();
        }
    }

    private void BiosView_OpenUefiSettingsRequested(object? sender, EventArgs e) => OpenUri("ms-settings:recovery");

    private void OpenTikTok_Click(object sender, RoutedEventArgs e) => OpenUri("https://www.tiktok.com/@dlrow.detrevni");

    private void OpenDiscord_Click(object sender, RoutedEventArgs e) => OpenUri("https://discord.gg/AKmnVr7EWu");

    private async void OpenOptimizationFromPostInstall_Click(object sender, RoutedEventArgs e)
    {
        await SwitchPageAsync(nameof(OptimizationPage));
        SetActiveOptimizationCategory("Basic", animate: true);
    }

    private void ApplyPostInstall_Click(object sender, RoutedEventArgs e)
    {
        var selected = new List<string>();
        if (PostRestorePointCheckBox.IsChecked == true) selected.Add("ponto de restauração");
        if (PostRuntimesCheckBox.IsChecked == true) selected.Add("runtimes");
        if (PostDriversCheckBox.IsChecked == true) selected.Add("HAGS e Game DVR, sem drivers de vídeo");
        if (PostDebloatCheckBox.IsChecked == true) selected.Add("desbloat");
        if (PostStorageCheckBox.IsChecked == true) selected.Add("armazenamento");
        if (PostLatencyCheckBox.IsChecked == true) selected.Add("serviços e energia");
        if (PostUtilitiesCheckBox.IsChecked == true) selected.Add("utilitários");
        if (PostPerformancePlanCheckBox.IsChecked == true) selected.Add("plano de alto desempenho");
        if (PostExplorerCleanCheckBox.IsChecked == true) selected.Add("otimização de latência do Explorer");

        if (selected.Count == 0)
        {
            _toastManager.Show("Selecione ao menos uma etapa para aplicar.", true);
            return;
        }

        PostInstallSelectionStatus.Text = "Aplicando etapas selecionadas...";
        var dialog = new PostInstallDialog(selected)
        {
            Owner = this
        };
        dialog.StartRequested += async () =>
        {
            try
            {
                var result = await ApplyPostInstallDirectAsync(dialog);
                dialog.Complete(result);
                PostInstallSelectionStatus.Text = result
                    ? "Etapas concluídas. Reinicie o Windows se solicitado."
                    : "Uma ou mais etapas não foram concluídas.";
                _toastManager.Show(result ? "Pós-formatação concluída pelo painel." : "Pós-formatação não concluída.", !result);
            }
            catch (Exception exception)
            {
                AppLogger.Error("Falha na central de pós-formatação", exception);
                dialog.Complete(false);
                _toastManager.Show(exception.Message, true);
            }
        };
        dialog.ShowDialog();
        if (dialog.DialogResult == false)
        {
            PostInstallSelectionStatus.Text = "Pronto para novas etapas.";
        }
    }

    private async Task<bool> ApplyPostInstallDirectAsync(PostInstallDialog dialog)
            {
                try
                {
                    ProcessRunner.EnsureAdministrator();
                    var phases = new List<Func<Task<bool>>>();
                    if (PostRestorePointCheckBox.IsChecked == true) phases.Add(() => Task.Run(CreateRestorePointDirect));
                    if (PostRuntimesCheckBox.IsChecked == true) phases.Add(InstallRuntimeBundleAsync);
                    if (PostDriversCheckBox.IsChecked == true) phases.Add(() => ApplyGraphicsDirectAsync());
                    if (PostDebloatCheckBox.IsChecked == true) phases.Add(() => ApplyDebloatDirectAsync());
                    if (PostStorageCheckBox.IsChecked == true) phases.Add(() => ApplyStorageDirectAsync());
                    if (PostLatencyCheckBox.IsChecked == true) phases.Add(() => ApplyLatencyDirectAsync());
                    if (PostUtilitiesCheckBox.IsChecked == true) phases.Add(() => InstallWingetPackagesDirectAsync(new[] { "7zip.7zip", "REALiX.HWiNFO", "Resplendence.LatencyMon", "Notepad++.Notepad++" }));
                    if (PostPerformancePlanCheckBox.IsChecked == true) phases.Add(ApplyPerformancePlanDirectAsync);
                    if (PostExplorerCleanCheckBox.IsChecked == true) phases.Add(ApplyExplorerCleanDirectAsync);

                    var allSucceeded = true;
                    for (var index = 0; index < phases.Count; index++)
                    {
                        PostInstallSelectionStatus.Text = $"Aplicando etapa {index + 1} de {phases.Count}...";
                        dialog.SetRunning(index);
                        bool success;
                        try
                        {
                            // Cada comando externo já possui seu próprio timeout. Não use
                            // WaitAsync aqui: ele deixa a etapa original executando em
                            // paralelo enquanto a próxima etapa começa.
                            success = await phases[index]();
                        }
                        catch (Exception exception)
                        {
                            AppLogger.Error($"Falha na etapa {index + 1} da pós-formatação.", exception);
                            _toastManager.Show($"A etapa {index + 1} falhou: {exception.Message}", true);
                            success = false;
                        }
                        dialog.SetResult(index, success);
                        if (!success)
                        {
                            allSucceeded = false;
                            AppLogger.Warning($"A etapa {index + 1} da pós-formatação não foi concluída; as próximas etapas continuarão.");
                        }
                    }
                    return allSucceeded;
                }
                catch (Exception exception)
                {
                    AppLogger.Error("Falha na execução direta da pós-formatação", exception);
                    _toastManager.Show(exception.Message, true);
                    return false;
                }
            }

            private static bool CreateRestorePointDirect()
            {
                using var restore = new ManagementClass("root\\default", "SystemRestore", null);
                var result = restore.InvokeMethod("CreateRestorePoint", new object[] { "dlrow-Pre-PostFormat", 100, 12 });
                return result is uint code && code == 0;
            }

            private static async Task<bool> InstallRuntimeBundleAsync()
            {
                var assetDirectory = Path.Combine(AppContext.BaseDirectory, "Assets");
                var archive = Path.Combine(assetDirectory, "Visual-C-Runtimes-All-in-One.zip");
                if (!File.Exists(archive))
                {
                    AppLogger.Warning("Pacote de runtimes não encontrado.");
                    return false;
                }

                var extractionDirectory = Path.Combine(Path.GetTempPath(), "dlrow-vc-runtimes");
                if (Directory.Exists(extractionDirectory)) Directory.Delete(extractionDirectory, true);
                Directory.CreateDirectory(extractionDirectory);
                try
                {
                    ZipFile.ExtractToDirectory(archive, extractionDirectory);
                    foreach (var installer in Directory.EnumerateFiles(extractionDirectory, "vcredist*.exe"))
                    {
                        var result = await ProcessRunner.RunCommandAsync(
                            installer,
                            new[] { "/quiet", "/norestart" },
                            elevated: true,
                            timeoutMs: 180_000);
                        if (!result.Started || (result.ExitCode != 0 && result.ExitCode != 3010 && result.ExitCode != 1638 && result.ExitCode != 1641))
                        {
                            AppLogger.Warning($"Runtime não instalado: {Path.GetFileName(installer)}", result.FriendlyMessage);
                            return false;
                        }
                    }

                    var directX = Path.Combine(assetDirectory, "dxwebsetup.exe");
                    if (!File.Exists(directX))
                    {
                        AppLogger.Warning("Instalador do DirectX não encontrado; continuando para verificar/instalar o .NET Desktop Runtime.");
                    }
                    else
                    {
                        var directXResult = await ProcessRunner.RunCommandAsync(
                            directX,
                            new[] { "/silent" },
                            elevated: true,
                            timeoutMs: 300_000);
                        if (!directXResult.Started || (directXResult.ExitCode != 0 && directXResult.ExitCode != 3010 && directXResult.ExitCode != 1638 && directXResult.ExitCode != 1641))
                        {
                            AppLogger.Warning("DirectX não foi instalado.", directXResult.FriendlyMessage);
                            return false;
                        }
                    }

                    var dotnet = await ProcessRunner.RunCommandAsync(
                        "winget.exe",
                        new[] { "install", "--id", "Microsoft.DotNet.DesktopRuntime.8", "--exact", "--silent", "--accept-package-agreements", "--accept-source-agreements" },
                        elevated: true,
                        timeoutMs: 300_000);
                    if (!dotnet.Started)
                    {
                        AppLogger.Warning("winget não está disponível; o .NET Desktop Runtime não foi instalado.");
                        return false;
                    }
                    return dotnet.ExitCode == 0 || dotnet.ExitCode == 3010 || dotnet.ExitCode == 1638 || dotnet.ExitCode == 1641;
                }
                finally
                {
                    if (Directory.Exists(extractionDirectory)) Directory.Delete(extractionDirectory, true);
                }
            }

            private async Task<bool> InstallWingetPackagesDirectAsync(IEnumerable<string> ids)
            {
                foreach (var id in ids)
                {
                    var result = await ProcessRunner.RunCommandAsync("winget.exe",
                        new[] { "install", "--id", id, "--exact", "--silent", "--accept-package-agreements", "--accept-source-agreements" },
                        elevated: true, timeoutMs: 300_000);
                    if (!result.Started)
                    {
                        AppLogger.Warning($"winget não está disponível; não foi possível instalar o utilitário: {id}", result.FriendlyMessage);
                        return false;
                    }
                    if (!IsSuccessfulInstallerExitCode(result.ExitCode))
                    {
                        _toastManager.Show($"{id}: {result.FriendlyMessage}", true);
                        return false;
                    }
                }
                return true;
            }

            private static bool IsSuccessfulInstallerExitCode(int exitCode) =>
                exitCode == 0 || exitCode == 3010 || exitCode == 1638 || exitCode == 1641;

            private static Task<bool> ApplyGraphicsDirectAsync()
            {
                return Task.Run(() =>
                {
                    var hags = RegistryService.SetDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2);
                    var dvr = RegistryService.SetDword(Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", 0);
                    var capture = RegistryService.SetDword(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0);
                    return hags.Success && dvr.Success && capture.Success;
                });
            }

            private static Task<bool> ApplyDebloatDirectAsync()
            {
                return Task.Run(() =>
                {
                    var consumer = RegistryService.SetDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures", 1);
                    var bing = RegistryService.SetDword(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0);

                    // Não desativar nem parar DiagTrack automaticamente: essa mudança pode afetar
                    // diagnósticos do Windows e não faz parte de uma remoção segura de bloatware.
                    if (!consumer.Success || !bing.Success)
                        AppLogger.Warning("Debloat concluído parcialmente", $"ConsumerFeatures={consumer.Success}; BingSearch={bing.Success}.");
                    return consumer.Success && bing.Success;
                });
            }

            private static async Task<bool> ApplyStorageDirectAsync()
            {
                var trim = await ProcessRunner.RunCommandAsync("fsutil.exe", "behavior set DisableDeleteNotify 0", elevated: true);
                var reserve = await ProcessRunner.RunCommandAsync("fsutil.exe", "storagereserve disable", elevated: true);
                var lastAccess = await ProcessRunner.RunCommandAsync("fsutil.exe", "behavior set disablelastaccess 1", elevated: true);
                var dot3 = await ProcessRunner.RunCommandAsync("fsutil.exe", "behavior set disable8dot3 1", elevated: true);
                var drive = Environment.GetEnvironmentVariable("SystemDrive")?.TrimEnd(':') ?? "C";
                var retrim = await ProcessRunner.RunCommandAsync("defrag.exe", $"{drive}: /L", elevated: true, timeoutMs: 180_000);

                var results = new[]
                {
                    ("TRIM", trim),
                    ("Reserva de armazenamento", reserve),
                    ("LastAccess", lastAccess),
                    ("Nomes 8.3", dot3),
                    ("Re-TRIM", retrim)
                };
                var failures = results
                    .Where(item => !item.Item2.Started || item.Item2.ExitCode != 0)
                    .Select(item => $"{item.Item1}: {item.Item2.FriendlyMessage}")
                    .ToArray();
                if (failures.Length > 0)
                {
                    AppLogger.Warning("Pós-instalação de armazenamento concluída parcialmente", string.Join(" | ", failures));
                    return false;
                }

                AppLogger.Info("Pós-instalação de armazenamento: todos os comandos terminaram com código zero.");
                return true;
            }

            private static async Task<bool> ApplyPerformancePlanDirectAsync()
            {
                // Tenta ativar o esquema Ultimate Performance ou High Performance
                var res = await ProcessRunner.RunCommandAsync("powercfg.exe", "/setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", elevated: true);
                if (!res.Success)
                {
                    res = await ProcessRunner.RunCommandAsync("powercfg.exe", "/setactive SCHEME_MIN", elevated: true);
                }
                return res.Success;
            }

            private static Task<bool> ApplyExplorerCleanDirectAsync()
            {
                return Task.Run(() =>
                {
                    var ext = RegistryService.SetDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt", 0);
                    var launch = RegistryService.SetDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "LaunchTo", 1);
                    var anim = RegistryService.SetDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarAnimations", 0);
                    if (!ext.Success || !launch.Success || !anim.Success)
                    {
                        AppLogger.Warning("Pós-instalação do Explorer concluída parcialmente",
                            $"HideFileExt={ext.Success}; LaunchTo={launch.Success}; TaskbarAnimations={anim.Success}.");
                        return false;
                    }
                    return true;
                });
            }

            private static async Task<bool> ApplyLatencyDirectAsync()
            {
                // Ajusta o plano de energia sem desativar serviços do Windows em segundo plano.
                var duplicate = await ProcessRunner.RunCommandAsync("powercfg.exe", "/duplicatescheme e9a42b02-d5df-448d-aa00-03f14749eb61", elevated: true);
                if (!duplicate.Success)
                {
                    AppLogger.Warning("Plano de energia de desempenho não pôde ser duplicado", duplicate.FriendlyMessage);
                    return false;
                }

                var schemeId = Regex.Match(duplicate.Combined, @"[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}").Value;
                if (string.IsNullOrWhiteSpace(schemeId))
                {
                    AppLogger.Warning("Plano de energia duplicado sem GUID válido");
                    return false;
                }

                var activate = await ProcessRunner.RunCommandAsync("powercfg.exe", $"/setactive {schemeId}", elevated: true);
                if (!activate.Success)
                {
                    AppLogger.Warning("Plano de energia duplicado não pôde ser ativado", activate.FriendlyMessage);
                    return false;
                }

                var usb = await ProcessRunner.RunCommandAsync("powercfg.exe", "/SETACVALUEINDEX SCHEME_CURRENT SUB_USB USBSELECTIVE 0", elevated: true);
                if (!usb.Success)
                {
                    AppLogger.Warning("Plano de energia ativado, mas USB Selective Suspend não foi alterado", usb.FriendlyMessage);
                    return false;
                }

                return true;
            }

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
            [nameof(MousePage)] = MousePage,
            [nameof(KeyboardPage)] = KeyboardPage,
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
        if (pageName == nameof(WindowsAppsPage)) _ = RefreshDebloatAsync();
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
        StatusText.Text = $"Painel local · {PageDisplayName(pageName)}";

        // A consulta do Windows nunca pode bloquear a troca de página ou deixar os controles inutilizáveis.
        if (pageName == nameof(HomePage))
        {
            _ = RefreshPowerPlanAsync();
        }
        else if (pageName == nameof(ComponentsPage))
        {
            ComponentsCpuNameText.Text = "Consultando...";
            ComponentsGpuNameText.Text = "Consultando...";
            ComponentsMemoryText.Text = "Consultando...";
            ComponentsStorageText.Text = "Consultando...";
            ComponentsCpuStatusText.Text = "Estado: verificando";
            ComponentsGpuStatusText.Text = "Estado: verificando";
            ComponentsMemoryStatusText.Text = "Estado: verificando";
            ComponentsStorageStatusText.Text = "Estado: verificando";
            _ = RefreshComponentsOverviewAsync();
        }
        else if (pageName == nameof(OptimizationPage))
        {
            OptimizationStateHeadline.Text = "Atualizando estado do Windows...";
            _ = RefreshOptimizationStateAsync();
            _ = RefreshOptimizationControllerStateAsync();
            _ = RefreshAdvancedHardwareStateAsync();
            _ = RefreshHardwareStateAsync();
        }
        else if (pageName == nameof(EnergyPage))
        {
            _ = RefreshPowerPlansAsync();
        }
        else if (pageName == nameof(ProcessorPage))
        {
            _ = RefreshAdvancedHardwareStateAsync();
            _ = RefreshHardwareStateAsync();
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
            MemoryUsageHeadline.Text = "Consultando a memória física...";
            _ = RefreshMemoryStateAsync();
        }
        else if (pageName == nameof(NetworkPage))
        {
            NetworkPage.IsEnabled = true;
            NetworkStateText.Text = "Consultando o adaptador ativo...";
            DnsStatusText.Text = "DNS atual: verificando";
            _ = RefreshNetworkStateAsync();
        }
        else if (pageName == nameof(StoragePage))
        {
            _ = RefreshStorageStatusAsync();
        }
        else if (pageName == nameof(SettingsPage))
        {
            LoadUserSettingsUi();
            _ = RefreshWindowsActivationAsync();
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
            var isComponentPage = pageName is nameof(ComponentsPage) or nameof(GpuPage) or nameof(MemoryPage) or nameof(ProcessorPage) or nameof(NetworkPage) or nameof(MousePage) or nameof(KeyboardPage) or nameof(StoragePage);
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

    private static string PageDisplayName(string pageName) => pageName switch
    {
        nameof(HomePage) => "home",
        nameof(ComponentsPage) => "componentes",
        nameof(GpuPage) => "gpu",
        nameof(GamesPage) => "jogos",
        nameof(OptimizationPage) => "otimização",
        nameof(MousePage) => "mouse",
        nameof(KeyboardPage) => "teclado",
        nameof(ProcessorPage) => "processador",
        nameof(MemoryPage) => "memória ram",
        nameof(StoragePage) => "armazenamento",
        nameof(NetworkPage) => "rede",
        nameof(RepairPage) => "reparo",
        nameof(DiagnosticsPage) => "diagnóstico",
        nameof(SettingsPage) => "perfil e ajustes",
        nameof(PostInstallPage) => "pós-formatação",
        nameof(WindowsAppsPage) => "apps windows",
        _ => "pronto"
    };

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
        _gamesRefreshTimer.Stop();
        _crosshairOverlay?.Close();
        _crosshairOverlay = null;
    }

    private void SetBusy(bool busy, string status)
    {
        StatusText.Text = $"Painel local · {status}";
        // O processamento pesado ocorre nos serviços assíncronos; não prendemos a navegação nem exibimos o cursor azul de espera.
        Mouse.OverrideCursor = null;
    }

    private void SetStatus(string status)
    {
        StatusText.Text = $"Painel local · {status}";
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

    private void OpenUri(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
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

    private void Logo_MouseEnter(object sender, MouseEventArgs e)
    {
        if (DlrowLogo.RenderTransform is not TransformGroup group || group.Children.Count < 2) return;
        var scale = (ScaleTransform)group.Children[0];
        var rotate = (RotateTransform)group.Children[1];
        var duration = new Duration(TimeSpan.FromMilliseconds(240));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.06, duration));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.06, duration));
        rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(6, duration));
    }

    private void Logo_MouseLeave(object sender, MouseEventArgs e)
    {
        if (DlrowLogo.RenderTransform is not TransformGroup group || group.Children.Count < 2) return;
        var scale = (ScaleTransform)group.Children[0];
        var rotate = (RotateTransform)group.Children[1];
        var duration = new Duration(TimeSpan.FromMilliseconds(260));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, duration));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, duration));
        rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, duration));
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
        if (e.Key != Key.F11) return;
        ToggleFullScreen();
        e.Handled = true;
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
