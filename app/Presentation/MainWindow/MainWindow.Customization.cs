using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media.Animation;
using System.Windows.Media;

namespace DlrowOptimizer;

/// <summary>
/// Abas da tela de Otimizações montadas em código: Personalização, Privacidade e Kernel, e a troca entre abas.
/// Parte de <see cref="MainWindow"/> extraída do monólito original de 2.841 linhas.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<string, (ToggleButton Toggle, TextBlock Tag)> _customizationControls = new();

    private IReadOnlyDictionary<string, CustomizationStatus> _customizationStatuses = new Dictionary<string, CustomizationStatus>(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, FrameworkElement> _optimizationSections = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, OptionRow> _customizationRows = new(StringComparer.OrdinalIgnoreCase);

    private string _activeOptimizationCategory = "Basic";

    private readonly HashSet<string> _customizationApplying = new(StringComparer.OrdinalIgnoreCase);

    private bool _synchronizingCustomizationUi;

    private void BuildOptimizationExtendedUi()
    {
        if (OptimizationExtendedHost is null) return;
        OptimizationExtendedHost.Children.Clear();
        _optimizationSections.Clear();
        _customizationControls.Clear();
        _customizationRows.Clear();

        _optimizationSections["Personalization"] = BuildCustomizationSection("Personalization", "Barra de tarefas, menu Iniciar e efeitos do Windows. Cada interruptor aplica na hora.", CustomizationController.PersonalizationOptions);
        _optimizationSections["Privacy"] = BuildCustomizationSection("Privacy", "O que o Windows coleta e compartilha deste PC. Cada interruptor aplica na hora.", CustomizationController.PrivacyOptions);
        _optimizationSections["Tweaks"] = BuildCustomizationSection("Tweaks", "Agendador, memória e relógio do sistema. Mexa só se souber o que cada ajuste faz.", CustomizationController.TweaksOptions);
        _optimizationSections["Energy"] = BuildEnergySection();
        _optimizationSections["Cleanup"] = BuildCleanupSection();
        foreach (var section in _optimizationSections.Values)
        {
            OptimizationExtendedHost.Children.Add(section);
        }
        SetActiveOptimizationCategory(_activeOptimizationCategory, animate: false);
    }

    /// <summary>
    /// Monta o conteúdo de uma aba: uma frase de contexto e as linhas de opção direto sobre
    /// o fundo da tela. O nome da seção é a própria aba, então o conteúdo não o repete.
    /// </summary>
    private StackPanel BuildCustomizationSection(string key, string lead, IReadOnlyList<CustomizationOption> options)
    {
        var section = new StackPanel { Tag = key };
        section.Children.Add(new TextBlock { Text = lead, Style = (Style)FindResource("SectionLead"), Margin = new Thickness(0, 0, 0, 6) });
        foreach (var option in options.Where(option => option.IsSupported))
        {
            section.Children.Add(option.Key.Equals("ContextMenuDelay", StringComparison.OrdinalIgnoreCase)
                ? CreateOptimizationSelectRow(option)
                : CreateOptimizationToggleRow(option));
        }
        return section;
    }

    /// <summary>Resolve um pincel da paleta dark fixa, com fallback caso o recurso não exista.</summary>
    private SolidColorBrush ThemeBrush(string key, string fallbackHex)
    {
        if (TryFindResource(key) is SolidColorBrush brush) return brush;
        var fallback = ColorConverter.ConvertFromString(fallbackHex) is Color color ? color : Colors.Transparent;
        return new SolidColorBrush(fallback);
    }

    /// <summary>
    /// Conteúdo de uma linha montada em código, igual ao das declaradas no XAML: título e
    /// explicação à esquerda, o estado lido do Windows e o controle à direita.
    /// </summary>
    private Grid CreateRowContent(string title, string detail, FrameworkElement control, out TextBlock titleBlock, out TextBlock state)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Center };
        titleBlock = new TextBlock { Text = title, Style = (Style)FindResource("RowTitle") };
        text.Children.Add(titleBlock);
        if (!string.IsNullOrWhiteSpace(detail)) text.Children.Add(new TextBlock { Text = detail, Style = (Style)FindResource("RowDetail") });
        grid.Children.Add(text);

        state = new TextBlock { Style = (Style)FindResource("RowState") };
        Grid.SetColumn(state, 1);
        grid.Children.Add(state);

        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 2);
        grid.Children.Add(control);
        return grid;
    }

    /// <summary>Linha que responde ao ponteiro e ao clique: o controle dela é um interruptor ou um seletor.</summary>
    private OptionRow CreateOptionRow(string title, string detail, FrameworkElement control, out TextBlock titleBlock, out TextBlock state) =>
        new() { Content = CreateRowContent(title, detail, control, out titleBlock, out state) };

    /// <summary>Linha parada, para quando a ação está num botão próprio e clicar na linha não faz nada.</summary>
    private Border CreateListRow(string title, string detail, FrameworkElement control)
    {
        var content = CreateRowContent(title, detail, control, out _, out var state);
        state.Visibility = Visibility.Collapsed;
        return new Border { Style = (Style)FindResource("ListRow"), Child = content };
    }

    /// <summary>
    /// Sinais discretos depois do título, só quando há algo a dizer: recomendado, exige
    /// atenção ou pede reinício. Ficam no mesmo bloco de texto para seguir a linha de base.
    /// </summary>
    private void AddRowSignals(TextBlock title, string key, bool controller)
    {
        void Add(string text, string styleKey) =>
            title.Inlines.Add(new Run(RowSignalSeparator + text) { Style = (Style)FindResource(styleKey) });

        if (controller ? IsProtectedController(key) : IsProtectedCustomization(key))
        {
            Add("Protegido", "RowSignal");
            return;
        }
        var presentation = GetPresentation(key, controller);
        if (presentation.Recommended) Add("Recomendado", "RowSignalMid");
        if (!IsSafePresentation(key)) Add("Atenção", "RowSignalWarning");
        if (presentation.RestartRequired) Add("Requer reinício", "RowSignal");
    }

    /// <summary>Espaço largo que separa o nome de um ajuste dos sinais que vêm depois dele.</summary>
    private const string RowSignalSeparator = "\u2003";

    /// <summary>A telemetria do Windows é preservada pelo controlador: a tela só permite restaurá-la.</summary>
    private static bool IsProtectedCustomization(string key) => key is "WindowsTelemetry";

    private static bool IsSafePresentation(string key) => key is not
        ("WindowsUpdatePause" or "DriverUpdates" or "SysMain" or "PrintSpooler" or
         "Hibernation" or "NagleAlgorithm" or "Win32PrioritySeparation" or "DynamicTick");

    /// <summary>
    /// Uma opção protegida nunca é ligada pelo Aetheris. Se outro programa já a alterou,
    /// o interruptor fica disponível só para devolver o padrão do Windows.
    /// </summary>
    private static void SyncCustomizationToggle(string key, ToggleButton toggle, CustomizationStatus status)
    {
        var isProtected = IsProtectedCustomization(key);
        toggle.IsEnabled = status.Available && (!isProtected || status.Enabled);
        // O detalhe lido (nomes do Registro e do serviço) fica para o registro e o diagnóstico, não para a dica.
        toggle.ToolTip = !isProtected
            ? null
            : status.Enabled
                ? "Alterado por outro programa. Desligue para restaurar o padrão do Windows; o Aetheris não volta a desativar."
                : "Protegido: o Aetheris não desativa a telemetria do Windows.";
    }

    private OptionRow CreateOptimizationToggleRow(CustomizationOption option)
    {
        var toggle = new ToggleButton { Style = (Style)FindResource("ToggleSwitch"), Tag = option.Key };
        AutomationProperties.SetName(toggle, option.Title);
        toggle.Checked += CustomizationToggle_Changed;
        toggle.Unchecked += CustomizationToggle_Changed;

        var row = CreateOptionRow(option.Title, option.Detail, toggle, out var title, out var state);
        state.Text = "Verificando";
        AddRowSignals(title, option.Key, controller: false);
        _customizationControls[option.Key] = (toggle, state);
        _customizationRows[option.Key] = row;
        return row;
    }

    private OptionRow CreateOptimizationSelectRow(CustomizationOption option)
    {
        var selector = new ComboBox { Width = 120, Tag = option.Key };
        AutomationProperties.SetName(selector, option.Title);
        foreach (var value in MenuDelayChoices) selector.Items.Add(MenuDelayLabel(value));
        selector.SelectionChanged += ContextMenuDelay_Changed;

        var row = CreateOptionRow(option.Title, option.Detail, selector, out var title, out var state);
        // O seletor já mostra o valor em vigor; a linha não repete o estado em texto.
        state.Visibility = Visibility.Collapsed;
        AddRowSignals(title, option.Key, controller: false);
        _customizationRows[option.Key] = row;
        _contextMenuDelaySelector = selector;
        return row;
    }

    private ComboBox? _contextMenuDelaySelector;

    private static readonly int[] MenuDelayChoices = { 0, 100, 200, 400 };

    private static string MenuDelayLabel(int milliseconds) => $"{milliseconds} ms";

    /// <summary>
    /// Põe no seletor o atraso que o Windows tem. Um valor fora das quatro opções entra na lista,
    /// para o seletor não afirmar outro; sem leitura, nada fica escolhido. Quem chama segura
    /// <see cref="_synchronizingCustomizationUi"/>, porque a troca não é uma escolha da pessoa.
    /// </summary>
    private void ShowMenuDelay(int? delay)
    {
        if (_contextMenuDelaySelector is not { } selector) return;
        var values = delay is { } current && !MenuDelayChoices.Contains(current)
            ? MenuDelayChoices.Append(current).Order().ToArray()
            : MenuDelayChoices;
        if (!values.Select(MenuDelayLabel).SequenceEqual(selector.Items.Cast<string>()))
        {
            selector.Items.Clear();
            foreach (var value in values) selector.Items.Add(MenuDelayLabel(value));
        }
        selector.SelectedIndex = delay is { } shown ? Array.IndexOf(values, shown) : -1;
    }

    private async void ContextMenuDelay_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_synchronizingCustomizationUi || sender is not ComboBox selector || selector.SelectedItem is not string value) return;
        if (!_customizationStatuses.TryGetValue("ContextMenuDelay", out var previous))
        {
            // Antes da primeira leitura não há valor do Windows para comparar: o seletor volta a não escolher nada,
            // e uma leitura começa, também depois de uma que falhou.
            _synchronizingCustomizationUi = true;
            ShowMenuDelay(null);
            _synchronizingCustomizationUi = false;
            SetStatus("Aguarde a leitura do Windows terminar.");
            _ = RefreshCustomizationStateAsync();
            return;
        }
        if (!int.TryParse(value.Replace(" ms", string.Empty, StringComparison.OrdinalIgnoreCase), out var delay) || !_customizationApplying.Add("ContextMenuDelay")) return;
        selector.IsEnabled = false;
        try
        {
            var result = await _customizationController.ApplyAsync("ContextMenuDelay", delay == 0, delay);
            if (!result.Success)
            {
                // O seletor volta ao que o Windows tem: o valor relido depois da falha, ou o de antes quando não houve releitura.
                _synchronizingCustomizationUi = true;
                ShowMenuDelay(result.Status.Value ?? previous.Value);
                _synchronizingCustomizationUi = false;
                Notify($"O atraso dos menus não mudou. {result.Message}", failed: true);
                return;
            }
            _customizationStatuses = new Dictionary<string, CustomizationStatus>(_customizationStatuses, StringComparer.OrdinalIgnoreCase) { ["ContextMenuDelay"] = result.Status };
            _synchronizingCustomizationUi = true;
            ShowMenuDelay(result.Status.Value);
            _synchronizingCustomizationUi = false;
            UpdateHomeHeadline();
            Notify(result.Message);
        }
        catch (Exception exception)
        {
            _synchronizingCustomizationUi = true;
            ShowMenuDelay(previous.Value);
            _synchronizingCustomizationUi = false;
            Notify($"O atraso dos menus não mudou. {exception.Message}", failed: true);
        }
        finally
        {
            selector.IsEnabled = true;
            _customizationApplying.Remove("ContextMenuDelay");
        }
    }

    private async Task RefreshCustomizationStateAsync()
    {
        if (!IsLoaded && OptimizationExtendedHost is null) return;
        try
        {
            var options = CustomizationController.PersonalizationOptions.Concat(CustomizationController.PrivacyOptions).Concat(CustomizationController.TweaksOptions);
            var statuses = await _customizationController.ReadAsync(options);
            _customizationStatuses = statuses.ToDictionary(item => item.Key, StringComparer.OrdinalIgnoreCase);
            _synchronizingCustomizationUi = true;
            foreach (var pair in _customizationRows)
            {
                if (_customizationStatuses.TryGetValue(pair.Key, out var status))
                    pair.Value.Visibility = status.Available ? Visibility.Visible : Visibility.Collapsed;
            }
            foreach (var pair in _customizationControls)
            {
                // A linha que está sendo gravada fica com quem a grava: o fim da gravação mostra o que o Windows respondeu.
                if (_customizationApplying.Contains(pair.Key) || !_customizationStatuses.TryGetValue(pair.Key, out var status)) continue;
                pair.Value.Toggle.IsChecked = status.Enabled;
                SyncCustomizationToggle(pair.Key, pair.Value.Toggle, status);
                SetRowState(pair.Value.Tag, status.Enabled);
            }
            if (_contextMenuDelaySelector is not null && !_customizationApplying.Contains("ContextMenuDelay") && _customizationStatuses.TryGetValue("ContextMenuDelay", out var menuDelay))
            {
                ShowMenuDelay(menuDelay.Value);
                _contextMenuDelaySelector.IsEnabled = menuDelay.Available;
            }
            _synchronizingCustomizationUi = false;
            UpdateHomeHeadline();
        }
        catch (Exception exception) { Notify("Estes ajustes não foram lidos: " + exception.Message, failed: true); }
        finally { _synchronizingCustomizationUi = false; }
    }

    private static bool RequiresCustomizationConfirmation(string key) => key is
        "WindowsTelemetry" or "NagleAlgorithm" or "Win32PrioritySeparation" or "DynamicTick" or "FastStartup";

    private static string CustomizationImpact(string key) => key switch
    {
        "WindowsTelemetry" => "serviços de diagnóstico serão alterados e alguns dados de telemetria deixarão de ser enviados",
        "NagleAlgorithm" => "as interfaces TCP/IP serão alteradas e a conexão pode oscilar",
        "Win32PrioritySeparation" => "a prioridade global de processamento será alterada para todo o sistema",
        "DynamicTick" => "a configuração de boot será alterada e exige reinicialização",
        "FastStartup" => "o desligamento híbrido do Windows será alterado",
        _ => "o comportamento do Windows será alterado"
    };

    private bool ConfirmCustomizationChange(string key)
    {
        if (!RequiresCustomizationConfirmation(key)) return true;
        return CleanConfirmationDialog.Confirm(this, "Alterar este ajuste?",
            $"{AsSentence(CustomizationImpact(key))}\n\nEle se desfaz depois, no mesmo interruptor.", "Alterar");
    }

    private async void CustomizationToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingCustomizationUi || sender is not ToggleButton toggle || toggle.Tag is not string key) return;
        var desired = toggle.IsChecked == true;
        if (!_customizationStatuses.TryGetValue(key, out var previous))
        {
            // Antes da primeira leitura não há estado para comparar nem para onde voltar: o interruptor volta, nada é
            // aplicado e uma leitura começa, também depois de uma que falhou.
            _synchronizingCustomizationUi = true;
            toggle.IsChecked = !desired;
            _synchronizingCustomizationUi = false;
            SetStatus("Aguarde a leitura do Windows terminar.");
            _ = RefreshCustomizationStateAsync();
            return;
        }
        if (!_customizationApplying.Add(key)) return;
        if (!ConfirmCustomizationChange(key))
        {
            _synchronizingCustomizationUi = true;
            toggle.IsChecked = previous.Enabled;
            _synchronizingCustomizationUi = false;
            _customizationApplying.Remove(key);
            return;
        }
        var title = AutomationProperties.GetName(toggle);
        try
        {
            toggle.IsEnabled = false;
            if (_customizationControls.TryGetValue(key, out var pendingControl)) SetRowBusy(pendingControl.Tag, desired);
            SetStatus(desired ? $"Aplicando {title}" : $"Restaurando {title}");

            // O Windows às vezes só aceita na segunda gravação; a linha só conta como aplicada
            // quando a releitura devolve o estado pedido.
            var result = await _customizationController.ApplyAsync(key, desired);
            var verified = result.Success && result.Status.Available && result.Status.Enabled == desired;
            if (!verified)
            {
                await Task.Delay(120);
                result = await _customizationController.ApplyAsync(key, desired);
                verified = result.Success && result.Status.Available && result.Status.Enabled == desired;
            }

            if (!verified)
            {
                _synchronizingCustomizationUi = true;
                toggle.IsChecked = result.Status.Available ? result.Status.Enabled : previous.Enabled;
                _synchronizingCustomizationUi = false;
                // "Aplicado" que a releitura não confirma não é resultado: a frase diz o que foi visto.
                Notify($"{title} não mudou. {(result.Success ? "O Windows não confirmou a alteração." : result.Message)}", failed: true);
                return;
            }

            _customizationStatuses = new Dictionary<string, CustomizationStatus>(_customizationStatuses, StringComparer.OrdinalIgnoreCase) { [key] = result.Status };
            UpdateHomeHeadline();
            Notify(result.Message);
        }
        catch (Exception exception)
        {
            _synchronizingCustomizationUi = true; toggle.IsChecked = previous.Enabled; _synchronizingCustomizationUi = false;
            Notify($"{title} não mudou. {exception.Message}", failed: true);
        }
        finally
        {
            // Sucesso ou falha, a linha volta a mostrar o que o Windows informa.
            if (_customizationControls.TryGetValue(key, out var control) && _customizationStatuses.TryGetValue(key, out var status))
            {
                SyncCustomizationToggle(key, control.Toggle, status);
                SetRowState(control.Tag, status.Enabled);
            }
            _customizationApplying.Remove(key);
        }
    }

    private void OptimizationCategory_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key }) OpenOptimizationCategory(key, animate: true);
    }

    /// <summary>Mostra uma aba e relê do Windows o que ela exibe.</summary>
    private void OpenOptimizationCategory(string key, bool animate)
    {
        SetActiveOptimizationCategory(key, animate);
        if (key.Equals("Energy", StringComparison.OrdinalIgnoreCase)) _ = RefreshPowerPlansAsync();
        if (key.Equals("Personalization", StringComparison.OrdinalIgnoreCase) || key.Equals("Privacy", StringComparison.OrdinalIgnoreCase) || key.Equals("Tweaks", StringComparison.OrdinalIgnoreCase)) _ = RefreshCustomizationStateAsync();
        if (key.Equals("Cleanup", StringComparison.OrdinalIgnoreCase)) _ = RefreshCleanupSizesAsync();
    }

    /// <summary>
    /// Leva à tela Otimizações já na aba pedida. É a abertura da tela que mostra a aba e relê o
    /// que ela exibe, então o atalho de outra tela e o resultado da busca chegam com a aba carregada.
    /// </summary>
    private Task OpenOptimizationPageAsync(string category)
    {
        _activeOptimizationCategory = category;
        return SwitchPageAsync(nameof(OptimizationPage));
    }

    /// <summary>
    /// Mostra uma aba da tela. "Basic" é a lista de essenciais, com a barra de perfis e de
    /// aplicação; as demais vivem no painel montado em código.
    /// </summary>
    private void SetActiveOptimizationCategory(string key, bool animate)
    {
        var normalized = _optimizationSections.Keys.FirstOrDefault(name => name.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? "Basic";
        _activeOptimizationCategory = normalized;
        var basic = normalized == "Basic";

        if (OptimizationBasicPanel is not null)
        {
            OptimizationBasicPanel.Visibility = basic ? Visibility.Visible : Visibility.Collapsed;
            if (basic) OptimizationBasicScrollViewer.ScrollToTop();
        }

        if (OptimizationExtendedScrollViewer is not null)
        {
            OptimizationExtendedScrollViewer.Visibility = basic ? Visibility.Collapsed : Visibility.Visible;
            OptimizationExtendedScrollViewer.ScrollToTop();
        }

        foreach (var section in _optimizationSections)
        {
            var visible = section.Key.Equals(normalized, StringComparison.OrdinalIgnoreCase);
            section.Value.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) continue;
            // O conteúdo da aba surge em 160 ms; sem animação quando o Windows pede movimento reduzido.
            section.Value.BeginAnimation(UIElement.OpacityProperty, animate && SystemParameters.ClientAreaAnimation
                ? new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }
                : null);
        }

        if (OptimizationTabs is null) return;
        foreach (var tab in OptimizationTabs.Children.OfType<Button>())
        {
            var selected = tab.Tag is string tabKey && tabKey.Equals(normalized, StringComparison.OrdinalIgnoreCase);
            tab.Style = (Style)FindResource(selected ? "TabButtonActive" : "TabButton");
        }
    }
}
