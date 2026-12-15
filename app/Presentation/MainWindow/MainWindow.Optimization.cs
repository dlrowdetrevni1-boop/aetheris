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
/// Painel de Otimização: toggles do OptimizationController, presets Básico/Otimizado/Extremo e aplicação em lote.
/// Parte de <see cref="MainWindow"/> extraída do monólito original de 2.841 linhas.
/// </summary>
public partial class MainWindow
{
    private SystemStateSnapshot? _optimizationSnapshot;

    private bool _synchronizingOptimizationUi;

    private bool _synchronizingControllerUi;

    private readonly Dictionary<string, (ToggleButton Toggle, TextBlock Tag)> _controllerControls = new();

    private IReadOnlyDictionary<string, OptimizationToggleStatus> _controllerStatuses = new Dictionary<string, OptimizationToggleStatus>();

    private readonly HashSet<string> _controllerApplying = new(StringComparer.OrdinalIgnoreCase);

    private bool _controllerBatchApplying;

    private static readonly IReadOnlyDictionary<string, (bool Recommended, bool RestartRequired)> ControllerPresentation = new Dictionary<string, (bool, bool)>(StringComparer.OrdinalIgnoreCase)
    {
        ["MouseAcceleration"] = (true, false),
        ["DriverUpdates"] = (false, false),
        ["GlobalNotifications"] = (false, false),
        ["UwpBackground"] = (true, false),
        ["MapsAutoUpdate"] = (false, false),
        ["StoreAutoDownload"] = (false, false),
        ["FullscreenOptimizations"] = (true, false),
        ["GameBar"] = (true, false),
        ["WindowsSearch"] = (false, true),
        ["SysMain"] = (false, false),
        ["PrintSpooler"] = (false, false),
        ["DiagnosticServices"] = (false, false),
        ["WindowsUpdatePause"] = (false, false),
        ["DeliveryOptimization"] = (false, false),
        ["EdgeBackground"] = (false, false),
        ["Hags"] = (true, true),
        ["Telemetry"] = (false, false), ["Mmcss"] = (true, false), ["NetworkThrottling"] = (false, false), ["PowerThrottling"] = (false, false),
        ["Hibernation"] = (false, true), ["MemoryCompression"] = (false, false)
    };

    private static readonly IReadOnlyDictionary<string, (bool Recommended, bool RestartRequired)> CustomizationPresentation = new Dictionary<string, (bool, bool)>(StringComparer.OrdinalIgnoreCase)
    {
        ["WindowsTelemetry"] = (false, false), ["LocationTracking"] = (false, false), ["AdvertisingId"] = (true, false), ["DiagnosticFeedback"] = (false, false),
        ["KeyboardResponse"] = (true, false), ["NagleAlgorithm"] = (false, true), ["Win32PrioritySeparation"] = (false, true), ["DynamicTick"] = (false, true),
        ["VisualEffects"] = (false, false), ["Transparency"] = (false, false), ["WebSearch"] = (false, false), ["CustomerExperience"] = (false, false),
        ["RecommendedApps"] = (false, false), ["NewsInterests"] = (false, false), ["TaskbarIcons"] = (false, false), ["FastStartup"] = (false, true),
        ["RecentItems"] = (false, false), ["RecentDocsTracking"] = (false, false), ["ContextMenuDelay"] = (false, false), ["TaskView"] = (false, false), ["Spotlight"] = (false, false)
    };

    private static (bool Recommended, bool RestartRequired) GetPresentation(string key, bool controller)
    {
        var map = controller ? ControllerPresentation : CustomizationPresentation;
        return map.TryGetValue(key, out var metadata) ? metadata : (false, false);
    }

    private static string FormatPresentation(string key, bool controller)
    {
        var metadata = GetPresentation(key, controller);
        return $"{(metadata.Recommended ? "RECOMENDADO" : "OPCIONAL")} · {(metadata.RestartRequired ? "REINÍCIO NECESSÁRIO" : "SEM REINÍCIO")}";
    }

    private static string FormatControllerState(OptimizationToggleStatus status)
    {
        if (!status.Available) return "Estado não exibido";
        var presentation = FormatPresentation(status.OptionKey, controller: true);
        var state = status.Enabled ? "ATIVADO" : "DESATIVADO";
        return $"{state} · {presentation}\n{status.Detail}";
    }

    private static string FormatCustomizationState(string key, CustomizationStatus status)
    {
        if (!status.Available) return "Estado não exibido";
        var state = status.Enabled ? "ATIVADO" : "DESATIVADO";
        return $"{state} · {FormatPresentation(key, controller: false)}\n{status.Detail}";
    }

    private void SetOptimizationProgress(bool active, string detail)
    {
        if (OptimizationModernProgress is not null)
            OptimizationModernProgress.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (active && OptimizationModernStateDetail is not null)
            OptimizationModernStateDetail.Text = detail;
    }

    private static string PendingToggleState(bool enabling) => enabling
        ? "ATIVANDO… aplicando e confirmando no Windows"
        : "RESTAURANDO… devolvendo o padrão do Windows";

    private void MarkControllerPending(string optionKey, bool enabling)
    {
        if (!_controllerControls.TryGetValue(optionKey, out var control)) return;
        control.Tag.Text = PendingToggleState(enabling);
        control.Tag.Foreground = ThemeBrush("ThemeTextMuted", "#99999E");
    }

    private TextBlock? GetLegacyOptimizationTag(OptimizationItem item) => item switch
    {
        OptimizationItem.Telemetry => OptTelemetryTag,
        OptimizationItem.Mmcss => OptMmcssTag,
        OptimizationItem.NetworkThrottling => OptNetworkTag,
        OptimizationItem.PowerThrottling => OptPowerThrottleTag,
        OptimizationItem.Hibernation => OptHibernationTag,
        OptimizationItem.SysMain => OptSysMainTag,
        OptimizationItem.MemoryCompression => OptMemoryCompressionTag,
        OptimizationItem.PrintSpooler => OptSpoolerTag,
        OptimizationItem.WindowsSearch => OptSearchTag,
        _ => null
    };

    private void MarkLegacyPending(OptimizationItem item, bool enabling)
    {
        var tag = GetLegacyOptimizationTag(item);
        if (tag is null) return;
        tag.Text = PendingToggleState(enabling);
        tag.Foreground = ThemeBrush("ThemeTextMuted", "#99999E");
    }

    private static string FormatToggleState(string key, bool enabled, string detail = "")
    {
        if (!enabled) return "DESATIVADO · Padrão do Windows mantido";
        var effect = key switch
        {
            "MouseAcceleration" => "ATIVADO · entrada 1:1 sem aceleração",
            "DriverUpdates" => "ATIVADO · atualizações automáticas limitadas",
            "GlobalNotifications" => "ATIVADO · notificações globais reduzidas",
            "UwpBackground" => "ATIVADO · apps UWP em segundo plano bloqueados",
            "MapsAutoUpdate" => "ATIVADO · atualização automática de mapas pausada",
            "StoreAutoDownload" => "ATIVADO · downloads automáticos da Store limitados",
            "FullscreenOptimizations" => "ATIVADO · otimizações de tela cheia aplicadas",
            "GameBar" => "ATIVADO · Game Bar/DVR desabilitado",
            "WindowsSearch" => "ATIVADO · indexação do Windows Search pausada",
            "SysMain" => "ATIVADO · pré-carregamento SysMain reduzido",
            "PrintSpooler" => "ATIVADO · Spooler de impressão pausado",
            "DiagnosticServices" => "ATIVADO · serviços de diagnóstico reduzidos",
            "WindowsUpdatePause" => "ATIVADO · atualização do Windows pausada",
            "DeliveryOptimization" => "ATIVADO · entrega otimizada reduzida",
            "EdgeBackground" => "ATIVADO · execução em segundo plano limitada",
            "Telemetry" => "ATIVADO · Telemetry/DiagTrack reduzida",
            "Mmcss" => "ATIVADO · prioridade multimídia ajustada",
            "NetworkThrottling" => "ATIVADO · throttling de rede reduzido",
            "PowerThrottling" => "ATIVADO · power throttling desativado",
            "Hibernation" => "ATIVADO · hibernação desativada",
            "MemoryCompression" => "ATIVADO · compressão de memória ajustada",
            "Hags" => "ATIVADO · agendamento de GPU solicitado",
            "Security" or "Privacy" or "Personalization" or "Tweaks" => "ATIVADO · ajuste aplicado e confirmado",
            _ => string.IsNullOrWhiteSpace(detail) ? "ATIVADO · ajuste aplicado e confirmado" : $"ATIVADO · {detail}"
        };
        return effect.Length > 96 ? effect[..96] + "…" : effect;
    }

    private async void QuickOptimize_Click(object sender, RoutedEventArgs e)
    {
        _toastManager.Show("Otimização rápida: atualizando o cache DNS.");
        SetBusy(true, "Aplicando otimização segura...");
        await RunCommandAsync("ipconfig.exe", "/flushdns", false);
        SetBusy(false, "Otimização concluída");
        LastActionText.Text = "Otimização concluída";
        LastActionDetail.Text = "Cache DNS atualizado pelo Windows. Nenhum arquivo pessoal foi removido.";
    }

    private async Task RefreshOptimizationStateAsync()
    {
        if (!IsLoaded) return;
        try
        {
            _synchronizingOptimizationUi = true;
            _optimizationSnapshot = await _stateInspector.ReadAsync();
            SetOptimizationControl(OptimizationItem.Telemetry, OptTelemetryToggle, OptTelemetryTag);
            SetOptimizationControl(OptimizationItem.Mmcss, OptMmcssToggle, OptMmcssTag);
            SetOptimizationControl(OptimizationItem.NetworkThrottling, OptNetworkToggle, OptNetworkTag);
            SetOptimizationControl(OptimizationItem.PowerThrottling, OptPowerThrottleToggle, OptPowerThrottleTag);
            SetOptimizationControl(OptimizationItem.Hibernation, OptHibernationToggle, OptHibernationTag);
            SetOptimizationControl(OptimizationItem.SysMain, OptSysMainToggle, OptSysMainTag);
            SetOptimizationControl(OptimizationItem.MemoryCompression, OptMemoryCompressionToggle, OptMemoryCompressionTag);
            SetOptimizationControl(OptimizationItem.PrintSpooler, OptSpoolerToggle, OptSpoolerTag);
            SetOptimizationControl(OptimizationItem.WindowsSearch, OptSearchToggle, OptSearchTag);

            var available = _optimizationSnapshot.Items.Values.Count(state => state.IsAvailable);
            var optimized = _optimizationSnapshot.Items.Values.Count(state => state.IsAvailable && state.IsOptimized);
            OptimizationStateHeadline.Text = $"{optimized} de {available} estados já estão otimizados no SO";
            OptimizationStateDetail.Text = $"Leitura concluída em {_optimizationSnapshot.CapturedAt:dd/MM/yyyy HH:mm:ss}. Nenhum valor foi alterado pela consulta.";
            OptimizationProfileDetail.Text = "Os toggles refletem o estado real lido no Windows; altere a seleção e aplique quando desejar.";
            UpdateHomeAppliedTweaksCard();
        }
        catch (Exception exception)
        {
            OptimizationStateHeadline.Text = "Não foi possível consultar o estado do Windows";
            OptimizationStateDetail.Text = exception.Message;
            SetStatus("Inspector indisponível");
        }
        finally
        {
            _synchronizingOptimizationUi = false;
        }
    }

    private void SetOptimizationControl(OptimizationItem item, ToggleButton toggle, TextBlock tag)
    {
        if (_optimizationSnapshot is null) return;
        var state = _optimizationSnapshot[item];
        var card = FindVisualParent<Border>(tag);
        if (!state.IsAvailable)
        {
            if (card is not null) card.Visibility = Visibility.Collapsed;
            return;
        }
        if (card is not null) card.Visibility = Visibility.Visible;
        toggle.IsChecked = state.IsOptimized;
        toggle.IsEnabled = true;
        tag.Text = $"{(state.IsOptimized ? "ATIVADO" : "DESATIVADO")} · {FormatPresentation(item.ToString(), controller: true)}\n{state.Detail}";
        tag.Foreground = ThemeBrush("ThemeTextMuted", "#99999E");
        tag.TextWrapping = TextWrapping.Wrap;
        toggle.ToolTip = state.Detail;
    }

    private static T? FindVisualParent<T>(DependencyObject child) where T : DependencyObject
    {
        var parent = VisualTreeHelper.GetParent(child);
        while (parent is not null)
        {
            if (parent is T match) return match;
            parent = VisualTreeHelper.GetParent(parent);
        }
        return null;
    }

    private void InitializeOptimizationControllerControls()
    {
        _controllerControls.Clear();
        _controllerControls["MouseAcceleration"] = (Opt24MouseAccelerationToggle, Opt24MouseAccelerationTag);
        _controllerControls["DriverUpdates"] = (Opt24DriverUpdatesToggle, Opt24DriverUpdatesTag);
        _controllerControls["GlobalNotifications"] = (Opt24NotificationsToggle, Opt24NotificationsTag);
        _controllerControls["UwpBackground"] = (Opt24UwpBackgroundToggle, Opt24UwpBackgroundTag);
        _controllerControls["MapsAutoUpdate"] = (Opt24MapsToggle, Opt24MapsTag);
        _controllerControls["StoreAutoDownload"] = (Opt24StoreToggle, Opt24StoreTag);
        _controllerControls["FullscreenOptimizations"] = (Opt24FsoToggle, Opt24FsoTag);
        _controllerControls["GameBar"] = (Opt24GameBarToggle, Opt24GameBarTag);
        _controllerControls["WindowsSearch"] = (Opt24SearchToggle, Opt24SearchTag);
        _controllerControls["SysMain"] = (Opt24SysMainToggle, Opt24SysMainTag);
        _controllerControls["PrintSpooler"] = (Opt24SpoolerToggle, Opt24SpoolerTag);
        _controllerControls["DiagnosticServices"] = (Opt24DiagnosticsToggle, Opt24DiagnosticsTag);
        _controllerControls["WindowsUpdatePause"] = (Opt24WindowsUpdateToggle, Opt24WindowsUpdateTag);
        _controllerControls["DeliveryOptimization"] = (Opt24DeliveryToggle, Opt24DeliveryTag);
        _controllerControls["EdgeBackground"] = (Opt24EdgeToggle, Opt24EdgeTag);
        _controllerControls["Hags"] = (Opt24HagsToggle, Opt24HagsTag);
        foreach (var pair in _controllerControls)
        {
            StyleLegacyOptimizationCard(pair.Value.Tag);
        }
        AddControllerPresentationBadges();
    }

    private void StyleLegacyOptimizationCard(TextBlock tag)
    {
        if (FindVisualParent<Border>(tag) is not Border card) return;
        card.Background = ThemeBrush("ThemeSurface", "#FFFFFF");
        card.BorderBrush = ThemeBrush("ThemeBorderSubtle", "#E4E4E9");
        card.BorderThickness = new Thickness(1);
        card.CornerRadius = new CornerRadius(14);
        card.Padding = new Thickness(16, 13, 16, 13);
        card.Margin = new Thickness(0, 0, 0, 9);
        card.SnapsToDevicePixels = true;
        card.MouseEnter += (_, _) => card.Background = ThemeBrush("ThemeRowHover", "#F1F2F5");
        card.MouseLeave += (_, _) => card.Background = ThemeBrush("ThemeSurface", "#FFFFFF");
    }

    private void AddControllerPresentationBadges()
    {
        foreach (var pair in _controllerControls)
        {
            AddPresentationBadgesToTag(pair.Key, pair.Value.Tag, controller: true);
        }

        foreach (var item in Enum.GetValues<OptimizationItem>())
        {
            var tag = GetLegacyOptimizationTag(item);
            if (tag is not null)
                AddPresentationBadgesToTag(item.ToString(), tag, controller: true);
        }
    }

    private void AddPresentationBadgesToTag(string key, TextBlock tag, bool controller)
    {
        if (FindVisualParent<StackPanel>(tag) is not StackPanel stack ||
            stack.Children.OfType<Panel>().Any(panel => panel.Tag as string == $"presentation:{key}"))
            return;

        var badges = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Tag = $"presentation:{key}",
            Margin = new Thickness(0, 4, 0, 0)
        };
        AddPresentationBadges(badges, key, controller);
        var tagIndex = stack.Children.IndexOf(tag);
        stack.Children.Insert(Math.Max(1, tagIndex - 1), badges);
    }

    private async Task RefreshOptimizationControllerStateAsync()
    {
        if (!IsLoaded) return;
        try
        {
            var statuses = await _optimizationController.GetAllOptimizationStatusAsync();
            _controllerStatuses = statuses.ToDictionary(status => status.OptionKey, StringComparer.OrdinalIgnoreCase);
            _synchronizingControllerUi = true;
            foreach (var pair in _controllerControls)
            {
                if (!_controllerStatuses.TryGetValue(pair.Key, out var status)) continue;
                var card = FindVisualParent<Border>(pair.Value.Tag);
                if (_unavailableOptimizationOptions.Contains(pair.Key))
                {
                    if (card is not null) card.Visibility = Visibility.Collapsed;
                    pair.Value.Toggle.IsEnabled = false;
                    continue;
                }
                if (!status.Available)
                {
                    if (card is not null) card.Visibility = Visibility.Collapsed;
                    continue;
                }
                if (card is not null) card.Visibility = Visibility.Visible;
                pair.Value.Toggle.IsChecked = status.Enabled;

                var isProtectedSysMain = pair.Key.Equals("SysMain", StringComparison.OrdinalIgnoreCase);
                // SysMain nunca pode ser desativado pelo Dlrow. Se já estiver alterado
                // externamente, o usuário ainda pode desmarcar para restaurar o padrão.
                pair.Value.Toggle.IsEnabled = !isProtectedSysMain || status.Enabled;
                pair.Value.Toggle.ToolTip = isProtectedSysMain
                    ? status.Enabled
                        ? "SysMain está alterado. Desmarque apenas para restaurar o padrão do Windows; o Dlrow não voltará a desativá-lo."
                        : "Protegido: o Dlrow não permite desativar o SysMain."
                    : status.Detail;
                pair.Value.Tag.Text = isProtectedSysMain
                    ? $"{FormatControllerState(status)}\n{(status.Enabled ? "Protegido: desmarque para restaurar o padrão do Windows." : "Protegido: o Dlrow não desativa o SysMain.")}"
                    : FormatControllerState(status);
                pair.Value.Tag.Foreground = ThemeBrush("ThemeTextMuted", "#99999E");
            }
            var available = _controllerStatuses.Values.Count(status => status.Available);
            var enabled = _controllerStatuses.Values.Count(status => status.Available && status.Enabled);
            OptimizationModernStateDetail.Text = $"{enabled} de {available} estados confirmados pelo Windows · leitura sem alteração";
            OptimizationModernStateText.Text = $"{enabled} opção(ões) ativas no SO · {_controllerStatuses.Count} verificadas";
            UpdateHomeAppliedTweaksCard();
        }
        catch (Exception exception)
        {
            OptimizationModernStateDetail.Text = $"Falha ao consultar estado real: {exception.Message}";
            _toastManager.Show("Não foi possível consultar todos os estados de Otimização.", true);
        }
        finally { _synchronizingControllerUi = false; }
    }

    private static bool RequiresControllerConfirmation(string key) => key is
        "DriverUpdates" or "MapsAutoUpdate" or "WindowsSearch" or "SysMain" or "PrintSpooler" or
        "WindowsUpdatePause" or "DeliveryOptimization" or "EdgeBackground";

    private static string ControllerImpact(string key) => key switch
    {
        "DriverUpdates" => "limitar atualizações automáticas de drivers pode reduzir correções de compatibilidade",
        "MapsAutoUpdate" => "pausar o serviço de mapas afeta atualizações offline do Windows",
        "WindowsSearch" => "pausar a indexação reduz a pesquisa de arquivos e pode exigir reinicialização",
        "SysMain" => "alterar o SysMain muda o pré-carregamento de aplicativos",
        "PrintSpooler" => "alterar o Spooler pode impedir impressão e descoberta de impressoras",
        "WindowsUpdatePause" => "pausar o Windows Update impede atualizações até a restauração",
        "DeliveryOptimization" => "alterar a entrega otimizada pode afetar downloads e atualizações",
        "EdgeBackground" => "desativar tarefas em segundo plano altera o comportamento do Edge",
        _ => "a alteração pode afetar recursos do Windows"
    };

    private bool ConfirmControllerChanges(IEnumerable<string> keys)
    {
        var impacts = keys.Where(RequiresControllerConfirmation).Select(ControllerImpact).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (impacts.Count == 0) return true;
        var message = "Você selecionou uma alteração que pode afetar recursos do Windows:\n\n• " + string.Join("\n• ", impacts) + "\n\nDeseja continuar?";
        return CleanConfirmationDialog.Confirm(this, "Confirmar alteração do Windows", message);
    }

    private void OptimizationControllerToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingControllerUi || !IsLoaded || sender is not ToggleButton toggle || toggle.Tag is not string optionKey || _unavailableOptimizationOptions.Contains(optionKey)) return;
        var desired = toggle.IsChecked == true;
        if (RequiresControllerConfirmation(optionKey) && !ConfirmControllerChanges(new[] { optionKey }))
        {
            _synchronizingControllerUi = true;
            if (_controllerStatuses.TryGetValue(optionKey, out var previousState)) toggle.IsChecked = previousState.Enabled;
            _synchronizingControllerUi = false;
            return;
        }
        OptimizationModernStateText.Text = desired ? "ATIVANDO… a alteração está sendo aplicada" : "RESTAURANDO… o padrão do Windows está sendo devolvido";
        MarkControllerPending(optionKey, desired);
        SetOptimizationProgress(true, PendingToggleState(desired));
        SetStatus("Aplicando alteração de Otimização em segundo plano...");
        _ = ApplyControllerToggleAsync(optionKey, toggle);
    }

    private async Task ApplyControllerToggleAsync(string optionKey, ToggleButton toggle)
    {
        if (!_controllerStatuses.TryGetValue(optionKey, out var previous) || !_controllerApplying.Add(optionKey)) return;
        var desired = toggle.IsChecked == true;
        try
        {
            var result = await _optimizationController.ApplyOptimization(optionKey, desired);
            if (!result.Success || !result.Status.Available)
            {
                _synchronizingControllerUi = true;
                toggle.IsChecked = previous.Enabled;
                _synchronizingControllerUi = false;
                await SuppressUnavailableOptimizationAsync(optionKey, result.Message);
                _toastManager.Show($"{optionKey}: removida do painel porque não pôde ser ativada. {result.Message}", true);
                return;
            }

            var updated = new Dictionary<string, OptimizationToggleStatus>(_controllerStatuses, StringComparer.OrdinalIgnoreCase) { [optionKey] = result.Status };
            _controllerStatuses = updated;
            if (_controllerControls.TryGetValue(optionKey, out var control))
            {
                control.Tag.Text = FormatControllerState(result.Status);
                control.Tag.Foreground = ThemeBrush("ThemeTextMuted", "#99999E");
                toggle.ToolTip = result.Status.Detail;
            }
            _toastManager.Show($"{optionKey}: {result.Message}");
        }
        catch (Exception exception)
        {
            _synchronizingControllerUi = true;
            toggle.IsChecked = previous.Enabled;
            _synchronizingControllerUi = false;
            await SuppressUnavailableOptimizationAsync(optionKey, exception.Message);
            _toastManager.Show($"{optionKey}: removida do painel porque ocorreu uma falha: {exception.Message}", true);
        }
        finally
        {
            _controllerApplying.Remove(optionKey);
            var enabled = _controllerStatuses.Values.Count(status => status.Available && status.Enabled);
            OptimizationModernStateText.Text = $"{enabled} opção(ões) ativas no SO · {_controllerStatuses.Count} verificadas";
            if (_controllerApplying.Count == 0 && !_controllerBatchApplying)
                SetOptimizationProgress(false, "Estado real confirmado pelo Windows");
        }
    }

    private async Task SuppressUnavailableOptimizationAsync(string optionKey, string reason)
    {
        _unavailableOptimizationOptions.Add(optionKey);
        AppLogger.Warning("Opção removida do painel após falha de aplicação", new { optionKey, reason });
        await UnavailableFeatureStore.SaveAsync(_unavailableOptimizationOptions);
        if (_controllerControls.TryGetValue(optionKey, out var control))
        {
            control.Toggle.IsEnabled = false;
            var card = FindVisualParent<Border>(control.Tag);
            if (card is not null) card.Visibility = Visibility.Collapsed;
        }
    }

    private void OptimizationCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border card || e.OriginalSource is ToggleButton) return;
        var toggle = FindVisualChild<ToggleButton>(card);
        if (toggle is null || !toggle.IsEnabled) return;
        toggle.IsChecked = !toggle.IsChecked;
        e.Handled = true;
    }

    private async void ApplyOptimizationController_Click(object sender, RoutedEventArgs e) => await ApplyControllerSelectionsAsync();

    private async Task ApplyControllerSelectionsAsync()
    {
        if (_controllerBatchApplying) return;
        _controllerBatchApplying = true;
        try
        {
            if (_controllerStatuses.Count == 0) await RefreshOptimizationControllerStateAsync();
            var changes = _controllerControls.Where(pair => pair.Value.Toggle.IsEnabled && _controllerStatuses.TryGetValue(pair.Key, out var status) && pair.Value.Toggle.IsChecked == true != status.Enabled).ToList();
            if (!ConfirmControllerChanges(changes.Select(change => change.Key)))
            {
                _synchronizingControllerUi = true;
                foreach (var change in changes)
                {
                    if (_controllerStatuses.TryGetValue(change.Key, out var status)) change.Value.Toggle.IsChecked = status.Enabled;
                }
                _synchronizingControllerUi = false;
                return;
            }
            if (changes.Count == 0)
            {
                _toastManager.Show("Nenhuma alteração pendente nos toggles da aba Otimização.");
                return;
            }

            var confirmSafeFallback = CleanConfirmationDialog.Confirm(this,
                "Segurança do Sistema - Safe Fallback",
                $"Você está prestes a aplicar {changes.Count} otimizações no sistema.\n\nPara garantir segurança máxima e rollback em 1 clique (Safe Fallback), o Aetheris criará um Ponto de Restauração do Windows (VSS) antes de modificar o registro.\n\nDeseja criar o ponto de restauração e prosseguir com a aplicação?");
            if (!confirmSafeFallback)
            {
                SetStatus("Aplicação cancelada pelo usuário.");
                return;
            }

            SetBusy(true, "Criando Ponto de Restauração do Windows (VSS Safe Fallback)...");
            var restoreResult = await _optimizationService.CreateRestorePointAsync();
            if (restoreResult.Success)
            {
                _toastManager.Show("Ponto de restauração 'Aetheris' criado com sucesso. Safe fallback ativo.");
                MarkHomeRestorePointCreated(true, restoreResult.Message);
            }
            else
            {
                var proceedWithoutRestorePoint = CleanConfirmationDialog.Confirm(
                    this,
                    "Ponto de restauração não criado",
                    $"O Windows não criou um ponto de restauração: {restoreResult.Message}\n\nNenhuma alteração do lote foi aplicada ainda. Continuar sem ponto de retorno pode dificultar a reversão. Deseja continuar mesmo assim?");

                if (!proceedWithoutRestorePoint)
                {
                    SetBusy(false, "Aplicação cancelada — ponto de restauração indisponível");
                    SetStatus("Lote cancelado: nenhuma otimização foi aplicada porque o ponto de restauração falhou.");
                    _toastManager.Show("Aplicação em lote cancelada; nenhuma otimização foi alterada.", true);
                    return;
                }

                _toastManager.Show("Você confirmou continuar sem ponto de restauração.", true);
            }

            SetBusy(true, "Aplicando otimizações em segundo plano...");
            BeginOperationProgress("Aplicando otimizações", $"Preparando {changes.Count} ajustes selecionados...");
            UpdateOperationProgress(5, "Iniciando a aplicação após a confirmação do ponto de restauração.");
            SetOptimizationProgress(true, $"ATIVANDO… aplicando {changes.Count} alteração(ões)");
            var failures = new List<string>();
            var changeIndex = 0;
            foreach (var change in changes)
            {
                changeIndex++;
                var desired = change.Value.Toggle.IsChecked == true;
                MarkControllerPending(change.Key, desired);
                UpdateOperationProgress((changeIndex - 1) * 90d / changes.Count + 5, $"Aplicando {changeIndex}/{changes.Count}: {change.Key}...");
                SetOptimizationProgress(true, PendingToggleState(desired));
                var result = await _optimizationController.ApplyOptimization(change.Key, desired);
                if (!result.Success)
                {
                    failures.Add($"{change.Key}: {result.Message}");
                    UpdateOperationProgress(changeIndex * 90d / changes.Count + 5, $"Ajuste não confirmado: {change.Key}. Atualizando o estado real...");
                    await SuppressUnavailableOptimizationAsync(change.Key, result.Message);
                }
                else
                {
                    UpdateOperationProgress(changeIndex * 90d / changes.Count + 5, $"Ajuste processado: {change.Key}. Confirmando o estado...");
                }
            }
            UpdateOperationProgress(97, "Relendo o estado real do Windows...");
            await RefreshOptimizationControllerStateAsync();
            SetBusy(false, "Otimização atualizada");
            if (failures.Count == 0)
            {
                await CompleteOperationProgressAsync("Otimização concluída", $"{changes.Count} ajustes foram processados e o estado foi relido.", true);
                _toastManager.Show($"Otimização aplicada com sucesso: {changes.Count} ajuste(s) confirmados pelo Windows.");
            }
            else
            {
                await CompleteOperationProgressAsync("Otimização parcial", $"{changes.Count - failures.Count}/{changes.Count} ajustes sem erro reportado. Consulte o estado real e os detalhes antes de tentar novamente.", false);
                _toastManager.Show($"Alguns ajustes falharam: {string.Join(" ", failures)}", true);
            }
        }
        catch (Exception exception)
        {
            if (OperationProgressPanel.Visibility == Visibility.Visible)
                await CompleteOperationProgressAsync("Falha na otimização", $"A operação foi interrompida: {exception.Message}", false);
            SetBusy(false, "Otimização interrompida");
            _toastManager.Show($"Não foi possível concluir o lote de otimizações: {exception.Message}", true);
        }
        finally
        {
            _controllerBatchApplying = false;
            SetOptimizationProgress(false, "Estado real confirmado pelo Windows");
        }
    }

    private void OptimizationToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingOptimizationUi || !IsLoaded) return;
        OptimizationProfileText.Text = "Personalizado";
        OptimizationProfileDetail.Text = "Seleção alterada. O estado será verificado novamente após aplicar.";
        SetStatus("Seleção de Optimization alterada");
    }

    private async void RefreshOptimization_Click(object sender, RoutedEventArgs e)
    {
        await RefreshOptimizationStateAsync();
        await RefreshOptimizationControllerStateAsync();
        SetStatus("Estado do Windows consultado novamente");
    }

    private void SetControllerPreset(IEnumerable<string> enabledKeys, string title, string detail)
    {
        var enabled = enabledKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _synchronizingControllerUi = true;
        foreach (var pair in _controllerControls)
        {
            // Presets nunca marcam controles indisponíveis/protegidos; o estado visual
            // continua refletindo o Windows em vez de uma seleção que não pode ser aplicada.
            if (!pair.Value.Toggle.IsEnabled) continue;
            pair.Value.Toggle.IsChecked = enabled.Contains(pair.Key);
        }
        _synchronizingControllerUi = false;
        OptimizationModernStateText.Text = $"Preset {title} selecionado · aguardando confirmação";
        OptimizationModernStateDetail.Text = detail;
        SetStatus($"Preset {title} selecionado; clique em Aplicar alterações para executar.");
    }

    private void OptimizedProfile_Click(object sender, RoutedEventArgs e)
    {
        SetControllerPreset(new[] { "MouseAcceleration", "GlobalNotifications", "UwpBackground", "StoreAutoDownload", "GameBar", "WindowsSearch", "EdgeBackground", "Hags" }, "Otimizado", "Ajustes gerais de entrada, captura, background e HAGS selecionados; serviços críticos permanecem intactos.");
        _synchronizingOptimizationUi = true;
        OptTelemetryToggle.IsChecked = true;
        OptMmcssToggle.IsChecked = true;
        OptNetworkToggle.IsChecked = true;
        OptPowerThrottleToggle.IsChecked = true;
        OptHibernationToggle.IsChecked = false;
        OptSysMainToggle.IsChecked = false;
        OptMemoryCompressionToggle.IsChecked = false;
        OptSpoolerToggle.IsChecked = false;
        OptSearchToggle.IsChecked = false;
        _synchronizingOptimizationUi = false;
        OptimizationProfileText.Text = "Otimizado";
        OptimizationProfileDetail.Text = "Preset seguro selecionado; confirme o estado real antes de aplicar.";
    }

    private void ExtremeProfile_Click(object sender, RoutedEventArgs e)
    {
        SetControllerPreset(OptimizationController.OptionKeys, "Máximo", "Todas as opções disponíveis foram selecionadas; serviços opcionais e atualizações podem ser afetados.");
        _synchronizingOptimizationUi = true;
        OptTelemetryToggle.IsChecked = true;
        OptMmcssToggle.IsChecked = true;
        OptNetworkToggle.IsChecked = true;
        OptPowerThrottleToggle.IsChecked = true;
        OptHibernationToggle.IsChecked = true;
        OptSysMainToggle.IsChecked = true;
        OptMemoryCompressionToggle.IsChecked = true;
        OptSpoolerToggle.IsChecked = false;
        OptSearchToggle.IsChecked = false;
        _synchronizingOptimizationUi = false;
        OptimizationProfileText.Text = "Desempenho Extremo";
        OptimizationProfileDetail.Text = "Opções de sistema selecionadas; Spooler e WSearch ficam fora por segurança de uso.";
        SetStatus("Perfil extremo selecionado");
    }

    private void BalancedProfile_Click(object sender, RoutedEventArgs e)
    {
        SetControllerPreset(Array.Empty<string>(), "Padrão", "Nenhum tweak adicional selecionado; o Windows será consultado novamente antes de qualquer aplicação.");
        _synchronizingOptimizationUi = true;
        OptTelemetryToggle.IsChecked = false;
        OptMmcssToggle.IsChecked = false;
        OptNetworkToggle.IsChecked = false;
        OptPowerThrottleToggle.IsChecked = false;
        OptHibernationToggle.IsChecked = false;
        OptSysMainToggle.IsChecked = false;
        OptMemoryCompressionToggle.IsChecked = false;
        OptSpoolerToggle.IsChecked = false;
        OptSearchToggle.IsChecked = false;
        _synchronizingOptimizationUi = false;
        OptimizationProfileText.Text = "Equilibrado/Padrão";
        OptimizationProfileDetail.Text = "Retorna os ajustes gerenciados ao comportamento padrão do Windows.";
        SetStatus("Perfil equilibrado selecionado");
    }

    private async void ApplyOptimization_Click(object sender, RoutedEventArgs e)
    {
        if (_optimizationSnapshot is null)
        {
            await RefreshOptimizationStateAsync();
            if (_optimizationSnapshot is null) return;
        }

        var targets = new Dictionary<OptimizationItem, bool>
        {
            [OptimizationItem.Telemetry] = OptTelemetryToggle.IsChecked == true,
            [OptimizationItem.Mmcss] = OptMmcssToggle.IsChecked == true,
            [OptimizationItem.NetworkThrottling] = OptNetworkToggle.IsChecked == true,
            [OptimizationItem.PowerThrottling] = OptPowerThrottleToggle.IsChecked == true,
            [OptimizationItem.Hibernation] = OptHibernationToggle.IsChecked == true,
            [OptimizationItem.SysMain] = OptSysMainToggle.IsChecked == true,
            [OptimizationItem.MemoryCompression] = OptMemoryCompressionToggle.IsChecked == true,
            [OptimizationItem.PrintSpooler] = OptSpoolerToggle.IsChecked == true,
            [OptimizationItem.WindowsSearch] = OptSearchToggle.IsChecked == true
        };
        var changes = targets.Where(pair => _optimizationSnapshot[pair.Key].IsAvailable && pair.Value != _optimizationSnapshot[pair.Key].IsOptimized).Select(pair => pair.Key).ToList();
        if (changes.Count == 0)
        {
            await RefreshOptimizationStateAsync();
            SetOptimizationProgress(false, "Estado real confirmado pelo Windows");
            SetStatus("Nenhuma alteração pendente");
            return;
        }
        SetOptimizationProgress(true, $"ATIVANDO… preparando {changes.Count} alteração(ões)");

        if (changes.Contains(OptimizationItem.PrintSpooler) || changes.Contains(OptimizationItem.WindowsSearch))
        {
            _toastManager.Show("Aviso: Spooler ou WSearch foram selecionados. A ação pode afetar impressão ou indexação.", true);
        }
        _toastManager.Show($"Aplicando {changes.Count} alteração(ões). Primeiro será criado um ponto de restauração pelo Windows.");
        SetBusy(true, "Criando ponto de restauração...");
        var restorePoint = await _optimizationService.CreateRestorePointAsync();
        if (!restorePoint.Success)
        {
            SetBusy(false, "Aplicação cancelada");
            SetOptimizationProgress(false, "Aplicação cancelada antes de alterar o Windows");
            _toastManager.Show("O ponto de restauração não foi criado; nenhuma alteração foi aplicada. " + restorePoint.Message, true);
            return;
        }

        var results = new List<string>();
        foreach (var item in changes)
        {
            SetBusy(true, $"Aplicando {GetOptimizationDisplayName(item)}...");
            var target = targets[item];
            MarkLegacyPending(item, target);
            SetOptimizationProgress(true, $"ATIVANDO… {GetOptimizationDisplayName(item)}");
            var result = target ? await _optimizationService.ApplyAsync(item) : await _optimizationService.RestoreAsync(item);
            results.Add(result.Success ? result.Message : $"Falhou: {GetOptimizationDisplayName(item)} — {result.Message}");
            await VerifyLegacyOptimizationAsync(item, target);
        }
        SetBusy(false, "Optimization atualizada");
        SetOptimizationProgress(false, "Estado real confirmado pelo Windows");
        LastActionText.Text = "Estado do sistema atualizado";
        LastActionDetail.Text = string.Join(" ", results);
        _toastManager.Show(string.Join(" ", results), results.Any(r => r.StartsWith("Falhou", StringComparison.OrdinalIgnoreCase)));
        await RefreshOptimizationStateAsync();
    }

    private async Task<bool> VerifyLegacyOptimizationAsync(OptimizationItem item, bool desired)
    {
        const int maxAttempts = 4;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt));
            try
            {
                var snapshot = await _stateInspector.ReadAsync();
                var state = snapshot[item];
                _optimizationSnapshot = snapshot;
                if (state.IsAvailable && state.IsOptimized == desired)
                {
                    _synchronizingOptimizationUi = true;
                    SetOptimizationControl(item, GetLegacyToggle(item), GetLegacyOptimizationTag(item)!);
                    _synchronizingOptimizationUi = false;
                    return true;
                }
                if (attempt == maxAttempts)
                {
                    _synchronizingOptimizationUi = true;
                    SetOptimizationControl(item, GetLegacyToggle(item), GetLegacyOptimizationTag(item)!);
                    _synchronizingOptimizationUi = false;
                    _toastManager.Show($"{GetOptimizationDisplayName(item)}: o Windows ainda informa o estado anterior; nenhuma confirmação falsa foi exibida.", true);
                    return false;
                }
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"[dlrow] Verificação pós-aplicação falhou para {item}, tentativa {attempt}: {exception.Message}");
                if (attempt == maxAttempts)
                {
                    _toastManager.Show($"{GetOptimizationDisplayName(item)}: não foi possível confirmar o estado no Windows.", true);
                    return false;
                }
            }
        }
        return false;
    }

    private ToggleButton GetLegacyToggle(OptimizationItem item) => item switch
    {
        OptimizationItem.Telemetry => OptTelemetryToggle,
        OptimizationItem.Mmcss => OptMmcssToggle,
        OptimizationItem.NetworkThrottling => OptNetworkToggle,
        OptimizationItem.PowerThrottling => OptPowerThrottleToggle,
        OptimizationItem.Hibernation => OptHibernationToggle,
        OptimizationItem.SysMain => OptSysMainToggle,
        OptimizationItem.MemoryCompression => OptMemoryCompressionToggle,
        OptimizationItem.PrintSpooler => OptSpoolerToggle,
        OptimizationItem.WindowsSearch => OptSearchToggle,
        _ => throw new ArgumentOutOfRangeException(nameof(item), item, null)
    };

    private static string GetOptimizationDisplayName(OptimizationItem item) => item switch
    {
        OptimizationItem.Telemetry => "Telemetry",
        OptimizationItem.Mmcss => "MMCSS",
        OptimizationItem.NetworkThrottling => "Network Throttling",
        OptimizationItem.PowerThrottling => "Power Throttling",
        OptimizationItem.Hibernation => "Hibernação",
        OptimizationItem.SysMain => "SysMain",
        OptimizationItem.MemoryCompression => "Memory Compression",
        OptimizationItem.PrintSpooler => "Spooler",
        OptimizationItem.WindowsSearch => "Windows Search",
        _ => item.ToString()
    };

    private async void CreateRestorePoint_Click(object sender, RoutedEventArgs e)
    {
        _toastManager.Show("Solicitando ao Windows um ponto de restauração (Safe Fallback via VSS)...");
        var clickedButton = sender as Button;
        object? originalContent = clickedButton?.Content;

        if (clickedButton is not null)
        {
            clickedButton.IsEnabled = false;
            clickedButton.Content = "Criando ponto...";
        }
        if (HomeRestoreTaskButton is not null && HomeRestoreTaskButton != clickedButton)
        {
            HomeRestoreTaskButton.IsEnabled = false;
            HomeRestoreTaskButton.Content = "Criando ponto...";
        }

        SetBusy(true, "Criando ponto de restauração do sistema (VSS)...");
        var result = await _optimizationService.CreateRestorePointAsync();

        if (clickedButton is not null)
        {
            clickedButton.IsEnabled = true;
            clickedButton.Content = originalContent ?? "Criar Ponto de Restauração";
        }
        if (HomeRestoreTaskButton is not null && HomeRestoreTaskButton != clickedButton)
        {
            HomeRestoreTaskButton.IsEnabled = true;
            HomeRestoreTaskButton.Content = "Criar ponto de restauração";
        }

        SetBusy(false, result.Success ? "Ponto de restauração criado (Safe Fallback ativo)" : "Ponto de restauração não criado");
        MarkHomeRestorePointCreated(result.Success, result.Message);
        SetStatus(result.Message);
        _toastManager.Show(result.Message, !result.Success);
    }
}
