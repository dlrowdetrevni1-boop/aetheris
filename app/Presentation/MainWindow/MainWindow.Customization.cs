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
/// Construção da UI dinâmica das sub-abas de Otimização e toggles de Personalização, Segurança, Privacidade e Tweaks.
/// Parte de <see cref="MainWindow"/> extraída do monólito original de 2.841 linhas.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<string, (ToggleButton Toggle, TextBlock Tag)> _customizationControls = new();

    private IReadOnlyDictionary<string, CustomizationStatus> _customizationStatuses = new Dictionary<string, CustomizationStatus>(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, FrameworkElement> _optimizationSections = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, Border> _customizationRows = new(StringComparer.OrdinalIgnoreCase);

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

        var security = BuildCustomizationSection("Security", "SEGURANÇA", "Ajustes de proteção com confirmação explícita e leitura do estado real do Windows.", CustomizationController.SecurityOptions);
        var personalization = BuildCustomizationSection("Personalization", "PERSONALIZAÇÃO", "Ajustes de shell e perfil do usuário, sempre lidos de HKCU antes da aplicação.", CustomizationController.PersonalizationOptions);
        var privacy = BuildCustomizationSection("Privacy", "PRIVACIDADE", "Estados reais de privacidade por Registro e serviços existentes do Windows.", CustomizationController.PrivacyOptions);
        var tweaks = BuildCustomizationSection("Tweaks", "TWEAKS", "Ajustes reversíveis de entrada, rede e prioridade com resultado explicado.", CustomizationController.TweaksOptions);
        var energy = BuildEnergySection();
        var cleanup = BuildCleanupSection();
        _optimizationSections["Security"] = security;
        _optimizationSections["Personalization"] = personalization;
        _optimizationSections["Privacy"] = privacy;
        _optimizationSections["Tweaks"] = tweaks;
        _optimizationSections["Energy"] = energy;
        _optimizationSections["Cleanup"] = cleanup;
        OptimizationExtendedHost.Children.Add(security);
        OptimizationExtendedHost.Children.Add(personalization);
        OptimizationExtendedHost.Children.Add(privacy);
        OptimizationExtendedHost.Children.Add(tweaks);
        OptimizationExtendedHost.Children.Add(energy);
        OptimizationExtendedHost.Children.Add(cleanup);
        SetActiveOptimizationCategory(_activeOptimizationCategory, animate: false);
    }

    /// <summary>
    /// Geometrias vetoriais dos icones das linhas de opcao. Sao Path preenchidos,
    /// entao permanecem nitidos em qualquer DPI e nao dependem de fonte de icones.
    /// </summary>
    private static readonly Dictionary<string, string> CustomizationSectionIcons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Security"] = "M12 2 L20 5.2 V11 C20 16 16.6 19.6 12 21.2 7.4 19.6 4 16 4 11 V5.2 Z",
        ["Personalization"] = "M3 5 h9 v2 H3 Z M16 5 h5 v2 h-5 Z M14 3.5 h2 v5 h-2 Z M3 11 h4 v2 H3 Z M11 11 h10 v2 H11 Z M9 9.5 h2 v5 H9 Z M3 17 h11 v2 H3 Z M18 17 h3 v2 h-3 Z M16 15.5 h2 v5 h-2 Z",
        ["Privacy"] = "M12 5 C6.5 5 2.7 9 1.5 12 2.7 15 6.5 19 12 19 17.5 19 21.3 15 22.5 12 21.3 9 17.5 5 12 5 Z M12 15.2 A3.2 3.2 0 1 1 12 8.8 3.2 3.2 0 0 1 12 15.2 Z",
        ["Tweaks"] = "M14.7 2 A6 6 0 0 0 9.3 10.6 L2 17.9 V22 h4.1 l7.3-7.3 A6 6 0 0 0 22 9.3 l-3.2 3.2 -3.3-3.3 3.2-3.2 A6 6 0 0 0 14.7 2 Z"
    };

    /// <summary>
    /// Monta uma seção de opções. O contêiner em si é transparente: o peso visual
    /// fica nas linhas, conforme o redesign — cada opção é uma linha arredondada
    /// própria em vez de um card dentro de outro card.
    /// </summary>
    private Border BuildCustomizationSection(string key, string title, string subtitle, IReadOnlyList<CustomizationOption> options)
    {
        var section = new Border { Background = Brushes.Transparent, Padding = new Thickness(0), Margin = new Thickness(0, 0, 0, 18), Tag = key };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = ThemeBrush("ThemeTextMuted", "#99999E"),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(4, 0, 0, 3)
        });
        stack.Children.Add(new TextBlock
        {
            Text = subtitle,
            Foreground = ThemeBrush("ThemeTextMuted", "#99999E"),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 0, 0, 10)
        });
        foreach (var option in options.Where(option => option.IsSupported))
        {
            var row = option.Key.Equals("ContextMenuDelay", StringComparison.OrdinalIgnoreCase)
                ? CreateOptimizationSelectRow(option, key)
                : CreateOptimizationToggleRow(option, key);
            stack.Children.Add(row);
        }
        section.Child = stack;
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
    /// Casca comum das linhas de opção: cantos suaves, borda discreta, respiro
    /// generoso e realce sutil ao passar o mouse. Todas as cores saem da paleta
    /// da aplicação, sem reconstrução de recursos em runtime.
    /// </summary>
    private Border CreateOptionShell(string tagKey)
    {
        var row = new Border
        {
            Background = ThemeBrush("ThemeSurface", "#FFFFFF"),
            BorderBrush = ThemeBrush("ThemeBorderSubtle", "#E4E4E9"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(20, 14, 20, 14),
            Margin = new Thickness(0, 0, 0, 8),
            SnapsToDevicePixels = true,
            Tag = tagKey
        };
        row.MouseEnter += (_, _) => row.Background = ThemeBrush("ThemeRowHover", "#F1F2F5");
        row.MouseLeave += (_, _) => row.Background = ThemeBrush("ThemeSurface", "#FFFFFF");
        return row;
    }

    /// <summary>Grade padrão da linha: ícone, texto elástico e controle à direita, todos centralizados verticalmente.</summary>
    private Grid CreateOptionGrid(string sectionKey, out StackPanel textPanel)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (CustomizationSectionIcons.TryGetValue(sectionKey, out var geometry))
        {
            var icon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(geometry),
                Fill = ThemeBrush("ThemeTextMid", "#4D4D52"),
                Stretch = Stretch.Uniform,
                Width = 16,
                Height = 16,
                Opacity = 0.75,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 14, 0)
            };
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);
        }

        textPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(textPanel, 1);
        grid.Children.Add(textPanel);
        return grid;
    }

    /// <summary>Pílula de aviso usada quando uma proteção do Windows não pode ser alterada pelo painel.</summary>
    private Border CreatePreservedBadge()
    {
        var badge = new Border
        {
            Background = ThemeBrush("ThemeSurfaceAlt", "#F4F5F7"),
            BorderBrush = ThemeBrush("ThemeBorderSubtle", "#E4E4E9"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 1, 7, 2),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "Proteção preservada",
                Foreground = ThemeBrush("ThemeTextMuted", "#99999E"),
                FontSize = 10,
                FontWeight = FontWeights.Medium
            }
        };
        return badge;
    }

    private Border CreateMetadataBadge(string text, Brush background, Brush foreground)
    {
        return new Border
        {
            Background = background,
            BorderBrush = background,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 1, 7, 2),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = text, Foreground = foreground, FontSize = 10, FontWeight = FontWeights.SemiBold }
        };
    }

    private static string PresentationCategory(string key, bool controller)
    {
        if (key is "VisualEffects" or "Transparency" or "TaskbarIcons" or "RecommendedApps" or "NewsInterests" or "Spotlight")
            return "Visual";
        if (key is "WindowsTelemetry" or "LocationTracking" or "AdvertisingId" or "DiagnosticFeedback" or "CustomerExperience" or "WebSearch")
            return "Privacidade";
        if (key is "Defender" or "Firewall" or "FastStartup")
            return "Segurança";
        if (key is "MouseAcceleration" or "FullscreenOptimizations" or "GameBar" or "Hags" or "Mmcss" or "NetworkThrottling" or "PowerThrottling")
            return "Desempenho";
        if (key is "NagleAlgorithm" or "Win32PrioritySeparation" or "DynamicTick" or "KeyboardResponse" or "ContextMenuDelay")
            return "Sistema";
        if (controller && key is "DriverUpdates" or "GlobalNotifications" or "UwpBackground" or "MapsAutoUpdate" or "StoreAutoDownload" or "WindowsSearch" or "SysMain" or "PrintSpooler" or "DiagnosticServices" or "WindowsUpdatePause" or "DeliveryOptimization" or "EdgeBackground")
            return "Windows";
        return "Sistema";
    }

    private void AddPresentationBadges(Panel titleLine, string key, bool controller)
    {
        var presentation = GetPresentation(key, controller);
        var category = PresentationCategory(key, controller);
        // Mantém os metadados dentro da identidade monocromática do produto.
        // Categoria de desempenho recebe contraste preto/branco; as demais usam cinza neutro.
        var categoryBrush = category switch
        {
            "Desempenho" => (ThemeBrush("ThemeAccent", "#171719"), Brushes.White),
            _ => (ThemeBrush("ThemeSurfaceAlt", "#F4F4F5"), ThemeBrush("ThemeTextMid", "#444444"))
        };
        titleLine.Children.Add(CreateMetadataBadge(
            category,
            categoryBrush.Item1,
            categoryBrush.Item2));
        var neutralBadgeBackground = ThemeBrush("ThemeSurfaceAlt", "#F4F4F5");
        var neutralBadgeForeground = ThemeBrush("ThemeTextMid", "#444444");
        titleLine.Children.Add(CreateMetadataBadge(
            presentation.Recommended ? "Recomendado" : "Opcional",
            neutralBadgeBackground,
            neutralBadgeForeground));
        titleLine.Children.Add(CreateMetadataBadge(
            IsSafePresentation(key, controller) ? "Seguro" : "Atenção",
            neutralBadgeBackground,
            neutralBadgeForeground));
        titleLine.Children.Add(CreateMetadataBadge(
            presentation.RestartRequired ? "Reinício necessário" : "Aplicação imediata",
            neutralBadgeBackground,
            neutralBadgeForeground));
    }

    private static bool IsSafePresentation(string key, bool controller) => key switch
    {
        "WindowsUpdatePause" or "DriverUpdates" or "SysMain" or "PrintSpooler" or
        "Hibernation" or "NagleAlgorithm" or "Win32PrioritySeparation" or "DynamicTick" => false,
        _ => true
    };

    private Border CreateOptimizationToggleRow(CustomizationOption option, string sectionKey)
    {
        var card = CreateOptionShell(option.Key);
        var grid = CreateOptionGrid(sectionKey, out var titlePanel);

        var titleLine = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleLine.Children.Add(new TextBlock
        {
            Text = option.Title,
            Foreground = ThemeBrush("ThemeTextStrong", "#252529"),
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center
        });
        AddPresentationBadges(titleLine, option.Key, controller: false);
        if (option.IsSecurity && !option.IsSupported) titleLine.Children.Add(CreatePreservedBadge());
        titlePanel.Children.Add(titleLine);
        titlePanel.Children.Add(new TextBlock
        {
            Text = option.Detail,
            Foreground = ThemeBrush("ThemeTextMuted", "#99999E"),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 590,
            Margin = new Thickness(0, 3, 0, 0)
        });
        var tag = new TextBlock
        {
            Text = $"{FormatPresentation(option.Key, controller: false)} · Lendo...",
            Foreground = ThemeBrush("ThemeTextMuted", "#99999E"),
            FontSize = 9.5,
            Margin = new Thickness(0, 3, 0, 0)
        };
        titlePanel.Children.Add(tag);

        ToggleButton toggle;
        if (option.IsSecurity && !option.IsSupported)
        {
            var openSecurityButton = new Button
            {
                Content = "Abrir Segurança",
                Style = (Style)FindResource("SecondaryButton"),
                Padding = new Thickness(10, 6, 10, 6),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 0, 0, 0),
                ToolTip = "Abre o painel oficial para ativar ou configurar esta proteção manualmente"
            };
            openSecurityButton.Click += OpenWindowsSecurity_Click;
            Grid.SetColumn(openSecurityButton, 2);
            grid.Children.Add(openSecurityButton);
            toggle = new ToggleButton { IsEnabled = false };
        }
        else
        {
            toggle = new ToggleButton
            {
                Style = (Style)FindResource("ToggleSwitch"),
                Tag = option.Key,
                IsEnabled = option.IsSupported,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 0, 0, 0)
            };
            toggle.Checked += CustomizationToggle_Changed;
            toggle.Unchecked += CustomizationToggle_Changed;
            toggle.ToolTip = option.Detail;
            Grid.SetColumn(toggle, 2);
            grid.Children.Add(toggle);
        }

        card.Child = grid;
        card.MouseLeftButtonUp += (sender, args) =>
        {
            if (args.OriginalSource is ToggleButton || !toggle.IsEnabled) return;
            toggle.IsChecked = !toggle.IsChecked;
            args.Handled = true;
        };
        _customizationControls[option.Key] = (toggle, tag);
        _customizationRows[option.Key] = card;
        return card;
    }

    private Border CreateOptimizationSelectRow(CustomizationOption option, string sectionKey)
    {
        var card = CreateOptionShell(option.Key);
        var grid = CreateOptionGrid(sectionKey, out var text);

        var titleLine = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleLine.Children.Add(new TextBlock
        {
            Text = option.Title,
            Foreground = ThemeBrush("ThemeTextStrong", "#252529"),
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center
        });
        AddPresentationBadges(titleLine, option.Key, controller: false);
        text.Children.Add(titleLine);
        text.Children.Add(new TextBlock
        {
            Text = option.Detail,
            Foreground = ThemeBrush("ThemeTextMuted", "#99999E"),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0)
        });
        var tag = new TextBlock
        {
            Text = $"{FormatPresentation(option.Key, controller: false)} · Lendo...",
            Foreground = ThemeBrush("ThemeTextMuted", "#99999E"),
            FontSize = 9.5,
            Margin = new Thickness(0, 3, 0, 0)
        };
        text.Children.Add(tag);

        var selector = new ComboBox
        {
            Width = 120,
            Tag = option.Key,
            SelectedIndex = 0,
            ToolTip = option.Detail,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0)
        };
        selector.Items.Add("0 ms");
        selector.Items.Add("100 ms");
        selector.Items.Add("200 ms");
        selector.Items.Add("400 ms");
        selector.SelectionChanged += ContextMenuDelay_Changed;
        Grid.SetColumn(selector, 2);
        grid.Children.Add(selector);

        card.Child = grid;
        _customizationControls[option.Key] = (new ToggleButton { IsEnabled = false }, tag);
        _customizationRows[option.Key] = card;
        _contextMenuDelaySelector = selector;
        return card;
    }

    private void OpenWindowsSecurity_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = "windowsdefender:", UseShellExecute = true });
        }
        catch (Exception exception)
        {
            _toastManager.Show($"Não foi possível abrir a Segurança do Windows: {exception.Message}", true);
        }
    }

    private ComboBox? _contextMenuDelaySelector;

    private async void ContextMenuDelay_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_synchronizingCustomizationUi || sender is not ComboBox selector || selector.SelectedItem is not string value || !_customizationStatuses.TryGetValue("ContextMenuDelay", out var previous)) return;
        if (!int.TryParse(value.Replace(" ms", string.Empty, StringComparison.OrdinalIgnoreCase), out var delay) || !_customizationApplying.Add("ContextMenuDelay")) return;
        selector.IsEnabled = false;
        if (_customizationControls.TryGetValue("ContextMenuDelay", out var pendingControl)) pendingControl.Tag.Text = "Aplicando...";
        try
        {
            var result = await _customizationController.ApplyAsync("ContextMenuDelay", delay == 0, delay);
            if (!result.Success)
            {
                _synchronizingCustomizationUi = true;
                selector.SelectedIndex = previous.Enabled ? 0 : 3;
                _synchronizingCustomizationUi = false;
                _toastManager.Show(result.Message, true);
                return;
            }
            _customizationStatuses = new Dictionary<string, CustomizationStatus>(_customizationStatuses, StringComparer.OrdinalIgnoreCase) { ["ContextMenuDelay"] = result.Status };
            if (_customizationControls.TryGetValue("ContextMenuDelay", out var control)) control.Tag.Text = result.Status.Enabled ? "0 ms · Ativado" : $"{delay} ms";
            _toastManager.Show(result.Message);
        }
        catch (Exception exception)
        {
            _synchronizingCustomizationUi = true;
            selector.SelectedIndex = previous.Enabled ? 0 : 3;
            _synchronizingCustomizationUi = false;
            _toastManager.Show("Alteração revertida: " + exception.Message, true);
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
            var options = CustomizationController.SecurityOptions.Concat(CustomizationController.PersonalizationOptions).Concat(CustomizationController.PrivacyOptions).Concat(CustomizationController.TweaksOptions);
            var statuses = await _customizationController.ReadAsync(options);
            _customizationStatuses = statuses.ToDictionary(item => item.Key, StringComparer.OrdinalIgnoreCase);
            _synchronizingCustomizationUi = true;
            foreach (var pair in _customizationControls)
            {
                if (!_customizationStatuses.TryGetValue(pair.Key, out var status)) continue;
                if (_customizationRows.TryGetValue(pair.Key, out var row)) row.Visibility = status.Available ? Visibility.Visible : Visibility.Collapsed;
                pair.Value.Toggle.IsChecked = status.Enabled;
                pair.Value.Toggle.IsEnabled = status.Available;
                pair.Value.Toggle.ToolTip = status.Detail;
                if (pair.Key.Equals("ContextMenuDelay", StringComparison.OrdinalIgnoreCase) && _contextMenuDelaySelector is not null)
                {
                    _contextMenuDelaySelector.SelectedIndex = status.Enabled ? 0 : 3;
                    _contextMenuDelaySelector.IsEnabled = status.Available;
                }
                pair.Value.Tag.Text = FormatCustomizationState(pair.Key, status);
                pair.Value.Tag.Foreground = ThemeBrush("ThemeTextMuted", "#99999E");
            }
            _synchronizingCustomizationUi = false;
        }
        catch (Exception exception) { _toastManager.Show("Falha ao consultar Segurança/Personalização: " + exception.Message, true); }
        finally { _synchronizingCustomizationUi = false; }
    }

    private static bool RequiresCustomizationConfirmation(string key) => key is
        "Defender" or "Firewall" or "WindowsTelemetry" or "NagleAlgorithm" or "Win32PrioritySeparation" or "DynamicTick" or "FastStartup";

    private static string CustomizationImpact(string key) => key switch
    {
        "Defender" => "a proteção em tempo real do Microsoft Defender será alterada; desativar reduz a proteção contra malware",
        "Firewall" => "o Firewall será alterado nos três perfis de rede; desativar reduz a proteção contra conexões não autorizadas",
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
        var message = $"Esta opção pode afetar o sistema:\n\n• {CustomizationImpact(key)}\n\nO estado anterior poderá ser restaurado pela mesma opção. Deseja continuar?";
        return CleanConfirmationDialog.Confirm(this, "Confirmar alteração do Windows", message);
    }

    private async void CustomizationToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingCustomizationUi || sender is not ToggleButton toggle || toggle.Tag is not string key || !_customizationStatuses.TryGetValue(key, out var previous) || !_customizationApplying.Add(key)) return;
        var desired = toggle.IsChecked == true;
        if (!ConfirmCustomizationChange(key))
        {
            _synchronizingCustomizationUi = true;
            toggle.IsChecked = previous.Enabled;
            _synchronizingCustomizationUi = false;
            _customizationApplying.Remove(key);
            return;
        }
        try
        {
            toggle.IsEnabled = false;
            if (_customizationControls.TryGetValue(key, out var pendingControl)) pendingControl.Tag.Text = "Aplicando...";

            BeginOperationProgress("Ajuste do Windows", $"Aplicando {key}...");
            UpdateOperationProgress(20, "Gravando a configuração...");
            var result = await _customizationController.ApplyAsync(key, desired);
            UpdateOperationProgress(72, "Relendo o estado real do Windows...");
            var verified = result.Success && result.Status.Available && result.Status.Enabled == desired;

            if (!verified)
            {
                UpdateOperationProgress(82, "O estado não foi confirmado; executando uma segunda tentativa...");
                await Task.Delay(120);
                result = await _customizationController.ApplyAsync(key, desired);
                verified = result.Success && result.Status.Available && result.Status.Enabled == desired;
            }

            if (!verified)
            {
                _synchronizingCustomizationUi = true;
                toggle.IsChecked = result.Status.Available ? result.Status.Enabled : previous.Enabled;
                _synchronizingCustomizationUi = false;
                await CompleteOperationProgressAsync("Ajuste não confirmado", "O Windows não confirmou a alteração; nenhuma confirmação de sucesso foi emitida.", false);
                _toastManager.Show(result.Message, true);
                return;
            }

            UpdateOperationProgress(100, "Estado confirmado pelo Windows.");
            _customizationStatuses = new Dictionary<string, CustomizationStatus>(_customizationStatuses, StringComparer.OrdinalIgnoreCase) { [key] = result.Status };
            if (_customizationControls.TryGetValue(key, out var control))
            {
                control.Tag.Text = FormatCustomizationState(key, result.Status);
                control.Tag.Foreground = ThemeBrush("ThemeTextMuted", "#99999E");
            }
            await CompleteOperationProgressAsync("Alteração confirmada", result.Message, true);
            _toastManager.Show(result.Message);
        }
        catch (Exception exception)
        {
            _synchronizingCustomizationUi = true; toggle.IsChecked = previous.Enabled; _synchronizingCustomizationUi = false;
            await CompleteOperationProgressAsync("Falha na alteração", exception.Message, false);
            _toastManager.Show("Alteração revertida: " + exception.Message, true);
        }
        finally
        {
            if (_customizationControls.TryGetValue(key, out var control)) control.Toggle.IsEnabled = _customizationStatuses.TryGetValue(key, out var status) && status.Available;
            _customizationApplying.Remove(key);
        }
    }

    private async void OptimizationCategory_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.Tag is not string key) return;
        SetActiveOptimizationCategory(key, animate: true);
        if (key.Equals("Energy", StringComparison.OrdinalIgnoreCase)) _ = RefreshPowerPlansAsync();
        if (key.Equals("Security", StringComparison.OrdinalIgnoreCase) || key.Equals("Personalization", StringComparison.OrdinalIgnoreCase) || key.Equals("Privacy", StringComparison.OrdinalIgnoreCase) || key.Equals("Tweaks", StringComparison.OrdinalIgnoreCase)) _ = RefreshCustomizationStateAsync();
        if (key.Equals("Cleanup", StringComparison.OrdinalIgnoreCase)) _ = RefreshCleanupSizesAsync();
        e.Handled = true;
        await Task.CompletedTask;
    }

    private void SetActiveOptimizationCategory(string key, bool animate)
    {
        var normalized = key.Equals("Security", StringComparison.OrdinalIgnoreCase) ? "Security" :
            key.Equals("Personalization", StringComparison.OrdinalIgnoreCase) ? "Personalization" :
            key.Equals("Energy", StringComparison.OrdinalIgnoreCase) ? "Energy" :
            key.Equals("Privacy", StringComparison.OrdinalIgnoreCase) ? "Privacy" :
            key.Equals("Tweaks", StringComparison.OrdinalIgnoreCase) ? "Tweaks" :
            key.Equals("Cleanup", StringComparison.OrdinalIgnoreCase) ? "Cleanup" : "Basic";
        _activeOptimizationCategory = normalized;

        if (OptimizationBasicScrollViewer is not null)
        {
            OptimizationBasicScrollViewer.Visibility = normalized.Equals("Basic", StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
            if (normalized.Equals("Basic", StringComparison.OrdinalIgnoreCase)) OptimizationBasicScrollViewer.ScrollToTop();
        }

        if (OptimizationExtendedScrollViewer is not null)
        {
            OptimizationExtendedScrollViewer.Visibility = normalized.Equals("Basic", StringComparison.OrdinalIgnoreCase) ? Visibility.Collapsed : Visibility.Visible;
            OptimizationExtendedScrollViewer.ScrollToTop();
        }

        if (OptimizationExtendedHost is not null)
        {
            OptimizationExtendedHost.Visibility = Visibility.Visible;
            if (!normalized.Equals("Basic", StringComparison.OrdinalIgnoreCase))
            {
                OptimizationExtendedHost.Children.OfType<FrameworkElement>().ToList().ForEach(section =>
                {
                    section.Visibility = section.Tag is string sectionKey && sectionKey.Equals(normalized, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
                    if (section.Visibility == Visibility.Visible)
                    {
                        section.Opacity = animate ? 0.72 : 1;
                        if (animate)
                        {
                            section.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.72, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
                        }
                    }
                });
            }
        }

        foreach (var item in FindVisualChildren<FrameworkElement>(OptimizationModernPanel))
        {
            if (_optimizationSections.Values.Any(section => ReferenceEquals(section, item))) continue;
            if (item.Tag is not string itemKey || !new[] { "Basic", "Security", "Personalization", "Privacy", "Tweaks", "Energy", "Cleanup" }.Contains(itemKey, StringComparer.OrdinalIgnoreCase)) continue;
            var selected = itemKey.Equals(normalized, StringComparison.OrdinalIgnoreCase);
            if (item is Border border)
            {
                // Um valor local sempre vence o Style no WPF: para a aba inativa devolvemos o controle
                // ao Trigger IsMouseOver do estilo OptimizationCategoryPill em vez de fixar Transparent.
                if (selected) border.Background = ThemeBrush("ThemeAccent", "#171719");
                else border.ClearValue(Border.BackgroundProperty);

                if (border.Child is TextBlock label)
                {
                    label.Foreground = selected ? Brushes.White : ThemeBrush("ThemeTextMid", "#4D4D52");
                    label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
                }
            }
            if (item is TextBlock text) { text.Background = selected ? ThemeBrush("ThemeAccent", "#171719") : Brushes.Transparent; text.Foreground = selected ? Brushes.White : ThemeBrush("ThemeTextMid", "#4D4D52"); }
        }
    }
}
