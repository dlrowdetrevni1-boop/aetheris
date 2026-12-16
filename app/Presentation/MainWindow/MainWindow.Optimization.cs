using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace DlrowOptimizer;

/// <summary>
/// Tela de Otimizações: interruptores do OptimizationController, perfis Padrão/Otimizado/Avançado e aplicação em lote.
/// Parte de <see cref="MainWindow"/> extraída do monólito original de 2.841 linhas.
/// </summary>
public partial class MainWindow
{
    private SystemStateSnapshot? _optimizationSnapshot;

    private bool _synchronizingOptimizationUi;

    private bool _synchronizingControllerUi;

    private readonly Dictionary<string, (ToggleButton Toggle, TextBlock Tag)> _controllerControls = new();

    private readonly Dictionary<string, OptionRow> _controllerRows = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] OptimizedPresetKeys =
    {
        "MouseAcceleration", "GlobalNotifications", "UwpBackground", "StoreAutoDownload", "GameBar", "WindowsSearch", "EdgeBackground", "Hags"
    };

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
        ["VisualEffects"] = (false, false), ["Transparency"] = (false, false), ["WebSearch"] = (false, false),
        ["RecommendedApps"] = (false, false), ["NewsInterests"] = (false, false), ["TaskbarIcons"] = (false, false), ["FastStartup"] = (false, true),
        ["RecentItems"] = (false, false), ["RecentDocsTracking"] = (false, false), ["ContextMenuDelay"] = (false, false), ["TaskView"] = (false, false), ["Spotlight"] = (false, false)
    };

    private static (bool Recommended, bool RestartRequired) GetPresentation(string key, bool controller)
    {
        var map = controller ? ControllerPresentation : CustomizationPresentation;
        return map.TryGetValue(key, out var metadata) ? metadata : (false, false);
    }

    /// <summary>Opções que o controlador se recusa a ligar; a tela só permite devolvê-las ao padrão do Windows.</summary>
    private static bool IsProtectedController(string key) => key is "SysMain" or "DiagnosticServices";

    private static string StateWord(bool enabled) => enabled ? "Ativado" : "Desativado";

    /// <summary>
    /// Escreve o estado lido do Windows ao lado do interruptor. Uma linha com alteração
    /// marcada e ainda não aplicada mostra "Pendente"; o nome acessível continua começando
    /// pelo estado real, que é o que um leitor de tela precisa ouvir primeiro.
    /// </summary>
    private void SetRowState(TextBlock tag, bool enabled, bool pending = false)
    {
        tag.Text = pending ? "Pendente" : StateWord(enabled);
        tag.Foreground = pending ? ThemeBrush("ThemeAccent", "#AEB9FF") : ThemeBrush("ThemeTextMuted", "#7D808D");
        AutomationProperties.SetName(tag, pending ? $"{StateWord(enabled)}, alteração pendente" : StateWord(enabled));
    }

    private void SetRowBusy(TextBlock tag, bool enabling)
    {
        tag.Text = enabling ? "Aplicando" : "Restaurando";
        tag.Foreground = ThemeBrush("ThemeTextMuted", "#7D808D");
        AutomationProperties.SetName(tag, tag.Text);
    }

    /// <summary>
    /// Liga ou desliga o indicador de trabalho da tela. Enquanto algo é aplicado, a barra
    /// de ação descreve a operação; ao terminar, volta ao resumo lido do Windows.
    /// </summary>
    private void SetOptimizationProgress(bool active, string activity = "")
    {
        if (OptimizationModernProgress is null) return;
        OptimizationModernProgress.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active)
        {
            UpdateControllerSummary();
            return;
        }
        OptimizationModernStateText.Text = activity;
        OptimizationModernStateDetail.Text = "O estado é relido do Windows ao terminar.";
        ApplyOptimizationControllerButton.IsEnabled = false;
    }

    /// <summary>Título da linha como o usuário lê, para mensagens. O interruptor carrega o título como nome acessível.</summary>
    private string ControllerTitle(string optionKey) =>
        _controllerControls.TryGetValue(optionKey, out var control) && AutomationProperties.GetName(control.Toggle) is { Length: > 0 } name
            ? name
            : optionKey;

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
        if (GetLegacyOptimizationTag(item) is { } tag) SetRowBusy(tag, enabling);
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
        SetRowState(tag, state.IsOptimized);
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
        _controllerRows.Clear();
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
            // Roda no construtor, antes de existir árvore visual: a linha é achada pela árvore lógica.
            if (FindLogicalAncestor<OptionRow>(pair.Value.Toggle) is not { } row) continue;
            _controllerRows[pair.Key] = row;
            if (FindLogicalDescendant<TextBlock>(row) is { } title) AddRowSignals(title, pair.Key, controller: true);
        }
    }

    /// <summary>
    /// Uma opção protegida nunca é ligada pelo Aetheris. Se outro programa já a alterou,
    /// o interruptor fica disponível só para devolver o padrão do Windows.
    /// </summary>
    private static void SyncControllerToggle(string key, ToggleButton toggle, OptimizationToggleStatus status)
    {
        var isProtected = IsProtectedController(key);
        toggle.IsEnabled = !isProtected || status.Enabled;
        toggle.ToolTip = !isProtected
            ? status.Detail
            : status.Enabled
                ? "Alterado por outro programa. Desligue para restaurar o padrão do Windows; o Aetheris não volta a desativar."
                : "Protegido: o Aetheris não desativa este serviço.";
    }

    /// <summary>Linhas cujo interruptor difere do estado lido do Windows e que ainda não estão sendo aplicadas.</summary>
    private List<KeyValuePair<string, (ToggleButton Toggle, TextBlock Tag)>> PendingControllerChanges() =>
        _controllerControls
            .Where(pair => pair.Value.Toggle.IsEnabled
                && !_controllerApplying.Contains(pair.Key)
                && _controllerStatuses.TryGetValue(pair.Key, out var status)
                && status.Available
                && pair.Value.Toggle.IsChecked == true != status.Enabled)
            .ToList();

    /// <summary>Perfil que coincide com os interruptores como estão agora, se houver.</summary>
    private Button? MatchingPresetButton()
    {
        var toggles = _controllerControls.Where(pair => pair.Value.Toggle.IsEnabled).ToList();
        if (toggles.Count == 0) return null;
        bool Matches(Func<string, bool> expected) => toggles.All(pair => pair.Value.Toggle.IsChecked == true == expected(pair.Key));
        if (Matches(_ => false)) return OptimizationPresetDefaultButton;
        if (Matches(key => OptimizedPresetKeys.Contains(key, StringComparer.OrdinalIgnoreCase))) return OptimizationPresetOptimizedButton;
        if (Matches(_ => true)) return OptimizationPresetAdvancedButton;
        return null;
    }

    /// <summary>
    /// Relê a seleção e atualiza o que depende dela: o estado de cada linha, o perfil que
    /// coincide com os interruptores e a barra de ação. O botão de aplicar só acende quando
    /// existe diferença entre a seleção e o Windows.
    /// </summary>
    private void UpdateControllerSummary()
    {
        if (OptimizationModernStateText is null || _controllerStatuses.Count == 0) return;
        var pending = PendingControllerChanges().Select(change => change.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in _controllerControls)
        {
            if (_controllerApplying.Contains(pair.Key) || !_controllerStatuses.TryGetValue(pair.Key, out var status) || !status.Available) continue;
            SetRowState(pair.Value.Tag, status.Enabled, pending.Contains(pair.Key));
        }

        var preset = MatchingPresetButton();
        foreach (var button in new[] { OptimizationPresetDefaultButton, OptimizationPresetOptimizedButton, OptimizationPresetAdvancedButton })
        {
            button.Style = (Style)FindResource(ReferenceEquals(button, preset) ? "TabButtonActive" : "TabButton");
        }

        // Com uma aplicação em curso, a barra continua descrevendo a operação.
        if (_controllerBatchApplying || _controllerApplying.Count > 0) return;

        var presetName = preset?.Content as string;
        if (pending.Count > 0)
        {
            OptimizationModernStateText.Text = pending.Count == 1 ? "1 alteração pendente" : $"{pending.Count} alterações pendentes";
            OptimizationModernStateDetail.Text = presetName is null
                ? "Nada foi aplicado ainda."
                : $"Perfil {presetName} marcado. Nada foi aplicado ainda.";
        }
        else
        {
            var shown = _controllerStatuses.Values.Where(status => status.Available && !_unavailableOptimizationOptions.Contains(status.OptionKey)).ToList();
            OptimizationModernStateText.Text = $"{shown.Count(status => status.Enabled)} de {shown.Count} ajustes ativos";
            OptimizationModernStateDetail.Text = presetName is null
                ? "Interruptores aplicam na hora. Perfis esperam o botão Aplicar."
                : $"Perfil {presetName} em uso. Interruptores aplicam na hora.";
        }
        ApplyOptimizationControllerButton.IsEnabled = pending.Count > 0;
    }

    private Task? _controllerRefresh;

    /// <summary>
    /// Relê do Windows o estado das otimizações e sincroniza os interruptores com ele.
    /// Chamadas simultâneas compartilham a mesma leitura, para que quem espera por ela
    /// (como o atalho da tela inicial) só continue depois que a tela estiver sincronizada.
    /// </summary>
    private Task RefreshOptimizationControllerStateAsync() =>
        _controllerRefresh is { IsCompleted: false } running ? running : _controllerRefresh = ReadOptimizationControllerStateAsync();

    private async Task ReadOptimizationControllerStateAsync()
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
                var shown = status.Available && !_unavailableOptimizationOptions.Contains(pair.Key);
                if (_controllerRows.TryGetValue(pair.Key, out var row)) row.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                if (!shown)
                {
                    // Uma linha escondida não pode entrar num perfil nem num lote.
                    pair.Value.Toggle.IsEnabled = false;
                    continue;
                }
                pair.Value.Toggle.IsChecked = status.Enabled;
                SyncControllerToggle(pair.Key, pair.Value.Toggle, status);
            }
            _synchronizingControllerUi = false;
            UpdateControllerSummary();
            UpdateHomeAppliedTweaksCard();
        }
        catch (Exception exception)
        {
            OptimizationModernStateText.Text = "O estado do Windows não foi lido";
            OptimizationModernStateDetail.Text = exception.Message;
            _toastManager.Show("Não foi possível ler o estado das otimizações.", true);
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
        // Desfazer à mão a marcação de um perfil devolve a linha ao estado do Windows: não há o que aplicar.
        if (_controllerStatuses.TryGetValue(optionKey, out var current) && current.Enabled == desired)
        {
            UpdateControllerSummary();
            return;
        }
        if (RequiresControllerConfirmation(optionKey) && !ConfirmControllerChanges(new[] { optionKey }))
        {
            _synchronizingControllerUi = true;
            if (_controllerStatuses.TryGetValue(optionKey, out var previousState)) toggle.IsChecked = previousState.Enabled;
            _synchronizingControllerUi = false;
            UpdateControllerSummary();
            return;
        }
        if (_controllerControls.TryGetValue(optionKey, out var control)) SetRowBusy(control.Tag, desired);
        SetOptimizationProgress(true, desired ? "Aplicando 1 ajuste" : "Restaurando 1 ajuste");
        SetStatus(desired ? "Aplicando ajuste" : "Restaurando o padrão do Windows");
        _ = ApplyControllerToggleAsync(optionKey, toggle);
    }

    private async Task ApplyControllerToggleAsync(string optionKey, ToggleButton toggle)
    {
        if (!_controllerStatuses.TryGetValue(optionKey, out var previous) || !_controllerApplying.Add(optionKey)) return;
        var desired = toggle.IsChecked == true;
        var title = ControllerTitle(optionKey);
        try
        {
            var result = await _optimizationController.ApplyOptimization(optionKey, desired);
            if (!result.Success || !result.Status.Available)
            {
                _synchronizingControllerUi = true;
                toggle.IsChecked = previous.Enabled;
                _synchronizingControllerUi = false;
                await SuppressUnavailableOptimizationAsync(optionKey, result.Message);
                _toastManager.Show($"{title} saiu da lista: o Windows recusou a alteração. {result.Message}", true);
                return;
            }

            _controllerStatuses = new Dictionary<string, OptimizationToggleStatus>(_controllerStatuses, StringComparer.OrdinalIgnoreCase) { [optionKey] = result.Status };
            SyncControllerToggle(optionKey, toggle, result.Status);
            _toastManager.Show($"{title}: {result.Message}");
        }
        catch (Exception exception)
        {
            _synchronizingControllerUi = true;
            toggle.IsChecked = previous.Enabled;
            _synchronizingControllerUi = false;
            await SuppressUnavailableOptimizationAsync(optionKey, exception.Message);
            _toastManager.Show($"{title} saiu da lista por uma falha: {exception.Message}", true);
        }
        finally
        {
            _controllerApplying.Remove(optionKey);
            if (_controllerApplying.Count == 0 && !_controllerBatchApplying) SetOptimizationProgress(false);
            else UpdateControllerSummary();
        }
    }

    private async Task SuppressUnavailableOptimizationAsync(string optionKey, string reason)
    {
        _unavailableOptimizationOptions.Add(optionKey);
        AppLogger.Warning("Opção removida do painel após falha de aplicação", new { optionKey, reason });
        await UnavailableFeatureStore.SaveAsync(_unavailableOptimizationOptions);
        if (_controllerControls.TryGetValue(optionKey, out var control)) control.Toggle.IsEnabled = false;
        if (_controllerRows.TryGetValue(optionKey, out var row)) row.Visibility = Visibility.Collapsed;
    }

    /// <summary>A linha inteira aciona o interruptor que ela contém.</summary>
    private void OptimizationRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not OptionRow row || e.OriginalSource is ToggleButton) return;
        var toggle = FindVisualChild<ToggleButton>(row);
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
            var changes = PendingControllerChanges();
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
                _toastManager.Show("Nenhuma alteração pendente.");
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
            SetOptimizationProgress(true, changes.Count == 1 ? "Aplicando 1 alteração" : $"Aplicando {changes.Count} alterações");
            var failures = new List<string>();
            var changeIndex = 0;
            foreach (var change in changes)
            {
                changeIndex++;
                var desired = change.Value.Toggle.IsChecked == true;
                var title = ControllerTitle(change.Key);
                SetRowBusy(change.Value.Tag, desired);
                UpdateOperationProgress((changeIndex - 1) * 90d / changes.Count + 5, $"Aplicando {changeIndex}/{changes.Count}: {title}...");
                SetOptimizationProgress(true, $"Aplicando {changeIndex} de {changes.Count}");
                var result = await _optimizationController.ApplyOptimization(change.Key, desired);
                if (!result.Success)
                {
                    failures.Add($"{title}: {result.Message}");
                    UpdateOperationProgress(changeIndex * 90d / changes.Count + 5, $"Ajuste não confirmado: {title}. Atualizando o estado real...");
                    await SuppressUnavailableOptimizationAsync(change.Key, result.Message);
                }
                else
                {
                    UpdateOperationProgress(changeIndex * 90d / changes.Count + 5, $"Ajuste processado: {title}. Confirmando o estado...");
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
            SetOptimizationProgress(false);
        }
    }

    private void OptimizationToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingOptimizationUi || !IsLoaded) return;
        OptimizationProfileText.Text = "Personalizado";
        OptimizationProfileDetail.Text = "Seleção alterada. O estado será verificado novamente após aplicar.";
        SetStatus("Seleção alterada");
    }

    private async void RefreshOptimization_Click(object sender, RoutedEventArgs e)
    {
        await RefreshOptimizationStateAsync();
        await RefreshOptimizationControllerStateAsync();
        SetStatus("Estado do Windows consultado novamente");
    }

    /// <summary>
    /// Marca os interruptores de um perfil sem aplicar nada: a diferença em relação ao
    /// Windows vira alteração pendente e só é gravada pelo botão de aplicar.
    /// </summary>
    private void SetControllerPreset(IEnumerable<string> enabledKeys, string title)
    {
        var enabled = enabledKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _synchronizingControllerUi = true;
        foreach (var pair in _controllerControls)
        {
            // Perfis nunca marcam controles indisponíveis ou protegidos; a linha continua
            // refletindo o Windows em vez de uma seleção que não pode ser aplicada.
            if (!pair.Value.Toggle.IsEnabled) continue;
            pair.Value.Toggle.IsChecked = enabled.Contains(pair.Key);
        }
        _synchronizingControllerUi = false;
        UpdateControllerSummary();
        SetStatus($"Perfil {title} marcado");
    }

    private void OptimizedProfile_Click(object sender, RoutedEventArgs e)
    {
        SetControllerPreset(OptimizedPresetKeys, "Otimizado");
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
        SetControllerPreset(OptimizationController.OptionKeys, "Avançado");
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
    }

    private void BalancedProfile_Click(object sender, RoutedEventArgs e)
    {
        SetControllerPreset(Array.Empty<string>(), "Padrão");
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
            SetOptimizationProgress(false);
            SetStatus("Nenhuma alteração pendente");
            return;
        }
        SetOptimizationProgress(true, $"Preparando {changes.Count} alterações");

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
            SetOptimizationProgress(false);
            _toastManager.Show("O ponto de restauração não foi criado; nenhuma alteração foi aplicada. " + restorePoint.Message, true);
            return;
        }

        var results = new List<string>();
        foreach (var item in changes)
        {
            SetBusy(true, $"Aplicando {GetOptimizationDisplayName(item)}...");
            var target = targets[item];
            MarkLegacyPending(item, target);
            SetOptimizationProgress(true, $"Aplicando {GetOptimizationDisplayName(item)}");
            var result = target ? await _optimizationService.ApplyAsync(item) : await _optimizationService.RestoreAsync(item);
            results.Add(result.Success ? result.Message : $"Falhou: {GetOptimizationDisplayName(item)} — {result.Message}");
            await VerifyLegacyOptimizationAsync(item, target);
        }
        SetBusy(false, "Otimização atualizada");
        SetOptimizationProgress(false);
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
            clickedButton.Content = originalContent ?? "Criar ponto de restauração";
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
