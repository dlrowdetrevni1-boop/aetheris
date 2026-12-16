using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DlrowOptimizer;

/// <summary>
/// Tela de Otimizações: interruptores do OptimizationController, perfis Padrão/Otimizado/Avançado e aplicação em lote.
/// Parte de <see cref="MainWindow"/> extraída do monólito original de 2.841 linhas.
/// </summary>
public partial class MainWindow
{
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
        // O detalhe lido (nomes do Registro e do serviço) fica para o registro e o diagnóstico, não para a dica.
        toggle.ToolTip = !isProtected
            ? null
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
        // Durante um lote, as linhas e a barra são escritas pelo próprio lote; o resumo volta quando ele termina.
        if (OptimizationModernStateText is null || _controllerStatuses.Count == 0 || _controllerBatchApplying) return;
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

        var hidden = _controllerControls.Keys.Count(key => _unavailableOptimizationOptions.Contains(key) && _controllerStatuses.TryGetValue(key, out var status) && status.Available);
        OptimizationHiddenNotice.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
        OptimizationHiddenText.Text = hidden == 1
            ? "1 ajuste saiu desta lista depois de uma alteração que falhou."
            : $"{hidden} ajustes saíram desta lista depois de alterações que falharam.";

        // Com um interruptor sendo aplicado, a barra continua descrevendo a operação.
        if (_controllerApplying.Count > 0) return;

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

    /// <summary>
    /// Desfaz o que estava marcado e não foi aplicado: cada interruptor volta ao último estado lido
    /// do Windows. É o que abrir a tela faz, na hora, sem esperar a leitura nova. O que a pessoa
    /// marcar depois disso fica, mesmo com a leitura a caminho.
    /// </summary>
    private void DiscardControllerSelection()
    {
        // Durante um lote a seleção é o que foi confirmado, e trocar de tela não a desfaz.
        if (_controllerBatchApplying) return;
        var marked = PendingControllerChanges();
        if (marked.Count == 0) return;
        _synchronizingControllerUi = true;
        foreach (var change in marked) change.Value.Toggle.IsChecked = _controllerStatuses[change.Key].Enabled;
        _synchronizingControllerUi = false;
        UpdateControllerSummary();
    }

    private Task? _controllerRefresh;

    /// <summary>
    /// Relê do Windows o estado das otimizações e leva os interruptores a ele, menos os que a
    /// pessoa marcou e ainda não aplicou. Chamadas simultâneas compartilham a mesma leitura, para
    /// que quem espera por ela (como o atalho da tela inicial) só continue depois que a tela
    /// estiver sincronizada.
    /// </summary>
    private Task RefreshOptimizationControllerStateAsync() =>
        _controllerRefresh is { IsCompleted: false } running ? running : _controllerRefresh = ReadOptimizationControllerStateAsync();

    private async Task ReadOptimizationControllerStateAsync()
    {
        if (!IsLoaded) return;
        try
        {
            var statuses = await _optimizationController.GetAllOptimizationStatusAsync();
            var known = _controllerStatuses;
            _controllerStatuses = statuses.ToDictionary(status => status.OptionKey, StringComparer.OrdinalIgnoreCase);
            _synchronizingControllerUi = true;
            foreach (var pair in _controllerControls)
            {
                // A linha que está sendo gravada fica com quem a grava: o fim da gravação mostra o que o Windows respondeu.
                if (_controllerApplying.Contains(pair.Key) || !_controllerStatuses.TryGetValue(pair.Key, out var status)) continue;
                var toggle = pair.Value.Toggle;
                var shown = status.Available && !_unavailableOptimizationOptions.Contains(pair.Key);
                if (_controllerRows.TryGetValue(pair.Key, out var row)) row.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                if (!shown)
                {
                    // Uma linha escondida não entra num perfil nem num lote, e o interruptor dela acompanha o Windows.
                    toggle.IsEnabled = false;
                    toggle.IsChecked = status.Enabled;
                    continue;
                }
                // A leitura só move o interruptor que mostrava o Windows. O que a pessoa marcou e ainda
                // não aplicou fica como ela deixou, mesmo marcado com a leitura a caminho.
                var marked = known.TryGetValue(pair.Key, out var previous) && toggle.IsChecked == true != previous.Enabled;
                if (!marked) toggle.IsChecked = status.Enabled;
                SyncControllerToggle(pair.Key, toggle, status);
            }
            _synchronizingControllerUi = false;
            UpdateControllerSummary();
            UpdateHomeHeadline();
        }
        catch (Exception exception)
        {
            OptimizationModernStateText.Text = "O estado do Windows não foi lido";
            OptimizationModernStateDetail.Text = exception.Message;
            Notify("O estado das otimizações não foi lido.", failed: true);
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

    /// <summary>Os efeitos que pedem confirmação, uma frase por linha; vazio quando nenhum ajuste pede.</summary>
    private static string DescribeControllerImpacts(IEnumerable<string> keys) =>
        string.Join("\n", keys
            .Where(RequiresControllerConfirmation)
            .Select(ControllerImpact)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(AsSentence));

    /// <summary>Um trecho vira frase: maiúscula no começo e ponto no fim.</summary>
    private static string AsSentence(string fragment) => char.ToUpperInvariant(fragment[0]) + fragment[1..] + ".";

    private void OptimizationControllerToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingControllerUi || !IsLoaded || sender is not ToggleButton toggle || toggle.Tag is not string optionKey || _unavailableOptimizationOptions.Contains(optionKey)) return;
        var desired = toggle.IsChecked == true;
        // Antes da primeira leitura não há estado para comparar nem para onde voltar: o interruptor volta e nada é aplicado.
        // A leitura começa aqui se nenhuma estiver a caminho, também depois de uma que falhou, então a frase vale sempre.
        if (!_controllerStatuses.TryGetValue(optionKey, out var current))
        {
            _synchronizingControllerUi = true;
            toggle.IsChecked = !desired;
            _synchronizingControllerUi = false;
            SetStatus("Aguarde a leitura do Windows terminar.");
            _ = RefreshOptimizationControllerStateAsync();
            return;
        }
        // Desfazer à mão a marcação de um perfil devolve a linha ao estado do Windows: não há o que aplicar.
        if (current.Enabled == desired)
        {
            UpdateControllerSummary();
            return;
        }
        if (RequiresControllerConfirmation(optionKey) && !CleanConfirmationDialog.Confirm(this, "Alterar este ajuste?",
                DescribeControllerImpacts(new[] { optionKey }) + "\n\nEle se desfaz depois, no mesmo interruptor.", "Alterar"))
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
                await SuppressUnavailableOptimizationAsync(optionKey, DescribeForLog(result));
                Notify($"{title} saiu da lista: {result.Message}", failed: true);
                return;
            }

            _controllerStatuses = new Dictionary<string, OptimizationToggleStatus>(_controllerStatuses, StringComparer.OrdinalIgnoreCase) { [optionKey] = result.Status };
            SyncControllerToggle(optionKey, toggle, result.Status);
            UpdateHomeHeadline();
            // A frase repete a palavra de estado que a linha mostra ao lado do interruptor.
            Notify($"{title}: {StateWord(result.Status.Enabled).ToLowerInvariant()} e confirmado pelo Windows." + (result.Note is null ? string.Empty : " " + result.Note));
        }
        catch (Exception exception)
        {
            _synchronizingControllerUi = true;
            toggle.IsChecked = previous.Enabled;
            _synchronizingControllerUi = false;
            await SuppressUnavailableOptimizationAsync(optionKey, exception.Message);
            Notify($"{title} saiu da lista por uma falha: {exception.Message}", failed: true);
        }
        finally
        {
            _controllerApplying.Remove(optionKey);
            if (_controllerApplying.Count == 0 && !_controllerBatchApplying) SetOptimizationProgress(false);
            else UpdateControllerSummary();
        }
    }

    /// <summary>O que vai para o registro quando um ajuste falha: a frase da tela e o que o controlador leu do Windows.</summary>
    private static string DescribeForLog(OptimizationToggleResult result) =>
        result.Status.Detail == result.Message ? result.Message : $"{result.Message} {result.Status.Detail}";

    private async Task SuppressUnavailableOptimizationAsync(string optionKey, string reason)
    {
        _unavailableOptimizationOptions.Add(optionKey);
        AppLogger.Warning("Opção removida do painel após falha de aplicação", new { optionKey, reason });
        await UnavailableFeatureStore.SaveAsync(_unavailableOptimizationOptions);
        if (_controllerControls.TryGetValue(optionKey, out var control)) control.Toggle.IsEnabled = false;
        if (_controllerRows.TryGetValue(optionKey, out var row)) row.Visibility = Visibility.Collapsed;
        UpdateHomeHeadline();
    }

    /// <summary>
    /// O caminho de volta dos ajustes escondidos: a lista dos recusados é esvaziada e o estado
    /// é relido, então cada linha reaparece como o Windows está e pode ser tentada outra vez.
    /// </summary>
    private async void RestoreHiddenOptimizations_Click(object sender, RoutedEventArgs e)
    {
        _unavailableOptimizationOptions.Clear();
        await UnavailableFeatureStore.SaveAsync(_unavailableOptimizationOptions);
        await RefreshOptimizationControllerStateAsync();
        SetStatus("Os ajustes voltaram à lista.");
    }

    /// <summary>
    /// Trava a seleção enquanto um lote é gravado: o que vai para o Windows é o que foi
    /// confirmado, e um clique no meio do caminho não muda isso.
    /// </summary>
    private void SetControllerSelectionLocked(bool locked)
    {
        OptimizationBasicList.IsEnabled = !locked;
        foreach (var button in new[] { OptimizationPresetDefaultButton, OptimizationPresetOptimizedButton, OptimizationPresetAdvancedButton })
            button.IsEnabled = !locked;
    }

    private async void ApplyOptimizationController_Click(object sender, RoutedEventArgs e) => await ApplyControllerSelectionsAsync();

    /// <summary>
    /// Grava as alterações pendentes da aba Essenciais. Uma confirmação só, que avisa do ponto
    /// de restauração e dos efeitos que pedem atenção; cancelar deixa a seleção como está.
    /// </summary>
    private async Task ApplyControllerSelectionsAsync()
    {
        if (_controllerBatchApplying) return;
        _controllerBatchApplying = true;
        try
        {
            if (_controllerStatuses.Count == 0) await RefreshOptimizationControllerStateAsync();
            var changes = PendingControllerChanges();
            if (changes.Count == 0) return;

            var wanted = changes.ToDictionary(change => change.Key, change => change.Value.Toggle.IsChecked == true, StringComparer.OrdinalIgnoreCase);
            var impacts = DescribeControllerImpacts(wanted.Keys);
            var question = "Antes de gravar, o Aetheris pede ao Windows um ponto de restauração. Com ele, a Restauração do Sistema devolve o computador ao estado de agora."
                + (impacts.Length == 0 ? string.Empty : "\n\n" + impacts)
                + "\n\nCada ajuste também se desfaz depois, no mesmo interruptor.";
            if (!CleanConfirmationDialog.Confirm(this, changes.Count == 1 ? "Aplicar 1 alteração?" : $"Aplicar {changes.Count} alterações?", question, "Aplicar"))
                return;

            // Da confirmação ao fim vale o que foi confirmado: a lista e os perfis não aceitam cliques.
            SetControllerSelectionLocked(true);
            SetOptimizationProgress(true, "Criando o ponto de restauração");
            SetStatus("Pedindo um ponto de restauração ao Windows");
            var restorePoint = await _restorePoints.CreateAsync();
            if (!restorePoint.Usable)
            {
                // Com a pergunta aberta nada está em andamento: a barra e a linha de estado deixam de anunciar trabalho.
                SetStatus(string.Empty);
                OptimizationModernProgress.Visibility = Visibility.Collapsed;
                OptimizationModernStateText.Text = "Ponto de restauração não criado";
                OptimizationModernStateDetail.Text = "Nada foi alterado ainda.";
                if (!CleanConfirmationDialog.Confirm(this, "Aplicar sem ponto de restauração?",
                        $"{restorePoint.Message}\n\nNada foi alterado ainda. Sem o ponto, cada ajuste ainda se desfaz no próprio interruptor, mas não há um retorno único para tudo.",
                        "Aplicar mesmo assim"))
                {
                    // A recusa do Windows já foi lida na pergunta; cancelar é uma escolha, não uma falha.
                    SetStatus("Nada foi aplicado. As alterações continuam marcadas como pendentes.");
                    return;
                }
            }
            // O que houve com o ponto acompanha o resultado: é ele que diz até onde a Restauração do Sistema volta.
            var restoreNote = restorePoint.Outcome switch
            {
                RestorePointOutcome.Created => string.Empty,
                RestorePointOutcome.Failed => " Sem ponto de restauração.",
                _ => " " + restorePoint.Message
            };

            var failures = new List<string>();
            var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // O que um ajuste gravado ainda precisa para valer vai no fim da frase do lote.
            var notes = new List<string>();
            for (var index = 0; index < changes.Count; index++)
            {
                var change = changes[index];
                var title = ControllerTitle(change.Key);
                SetRowBusy(change.Value.Tag, wanted[change.Key]);
                SetOptimizationProgress(true, $"Aplicando {index + 1} de {changes.Count}");
                SetStatus($"Aplicando {title}");
                var result = await _optimizationController.ApplyOptimization(change.Key, wanted[change.Key]);
                if (result.Success && result.Status.Available)
                {
                    // A linha mostra o que o Windows respondeu sem esperar as outras.
                    SetRowState(change.Value.Tag, result.Status.Enabled);
                    if (result.Note is not null) notes.Add(result.Note);
                    continue;
                }
                failures.Add($"{title} saiu da lista: {result.Message}");
                failed.Add(change.Key);
                await SuppressUnavailableOptimizationAsync(change.Key, DescribeForLog(result));
            }

            await RefreshOptimizationControllerStateAsync();
            // Um ajuste que falhou não conta como confirmado, mesmo que a releitura coincida com o pedido.
            var confirmed = wanted.Count(pair => !failed.Contains(pair.Key) && _controllerStatuses.TryGetValue(pair.Key, out var status) && status.Enabled == pair.Value);
            var pendingNote = notes.Count == 0 ? string.Empty : " " + string.Join(" ", notes);
            if (failures.Count == 0 && confirmed == changes.Count)
                Notify((confirmed == 1 ? "1 alteração aplicada e confirmada pelo Windows." : $"{confirmed} alterações aplicadas e confirmadas pelo Windows.") + restoreNote + pendingNote);
            else
                Notify($"{confirmed} de {changes.Count} alterações confirmadas pelo Windows. {string.Join(" ", failures)}".TrimEnd() + restoreNote + pendingNote, failed: true);
        }
        catch (Exception exception)
        {
            AppLogger.Error("A aplicação das otimizações parou no meio.", exception);
            await RefreshOptimizationControllerStateAsync();
            Notify($"A aplicação parou: {exception.Message}", failed: true);
        }
        finally
        {
            _controllerBatchApplying = false;
            SetControllerSelectionLocked(false);
            SetOptimizationProgress(false);
        }
    }

    /// <summary>
    /// Marca os interruptores de um perfil sem aplicar nada: a diferença em relação ao
    /// Windows vira alteração pendente e só é gravada pelo botão de aplicar.
    /// </summary>
    private void SetControllerPreset(IEnumerable<string> enabledKeys)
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
    }

    private void OptimizedProfile_Click(object sender, RoutedEventArgs e) => SetControllerPreset(OptimizedPresetKeys);

    private void ExtremeProfile_Click(object sender, RoutedEventArgs e) => SetControllerPreset(OptimizationController.OptionKeys);

    private void BalancedProfile_Click(object sender, RoutedEventArgs e) => SetControllerPreset(Array.Empty<string>());

    /// <summary>
    /// Pede um ponto de restauração sem aplicar nada. O botão existe na tela inicial e na barra
    /// de Otimizações: os dois dizem o que está acontecendo e esperam a resposta do Windows.
    /// </summary>
    private async void CreateRestorePoint_Click(object sender, RoutedEventArgs e)
    {
        var buttons = new[] { HomeRestoreTaskButton, OptimizationRestorePointButton };
        var label = HomeRestoreTaskButton.Content;
        foreach (var button in buttons)
        {
            button.IsEnabled = false;
            button.Content = "Criando o ponto de restauração";
        }
        SetStatus("Pedindo um ponto de restauração ao Windows");
        try
        {
            var result = await _restorePoints.CreateAsync();
            Notify(result.Message, failed: result.Outcome != RestorePointOutcome.Created);
        }
        catch (Exception exception)
        {
            AppLogger.Error("O pedido do ponto de restauração falhou.", exception);
            Notify("O pedido do ponto de restauração falhou. O registro do Aetheris tem os detalhes.", failed: true);
        }
        finally
        {
            foreach (var button in buttons)
            {
                button.Content = label;
                button.IsEnabled = true;
            }
        }
    }
}
