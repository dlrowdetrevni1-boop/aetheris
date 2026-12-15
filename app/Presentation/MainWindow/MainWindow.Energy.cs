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
/// Gerenciamento de Energia: esquemas via powercfg, hibernação, presets e desbloqueio de opções avançadas.
/// Parte de <see cref="MainWindow"/> extraída do monólito original de 2.841 linhas.
/// </summary>
public partial class MainWindow
{
    private bool _synchronizingEnergyUi;

    private StackPanel? _optimizationPowerPlansHost;

    private ToggleButton? _optimizationHibernateToggle;

    private async Task RefreshPowerPlanAsync()
    {
        PowerMode.Text = "Consultando...";
        PowerMode.Text = await _powerPlanService.ReadActivePlanAsync();
        UpdateHomePowerCard();
    }

    private static string? GetActivePowerScheme()
    {
        var output = ProcessRunner.Capture("powercfg.exe", "/getactivescheme", timeoutMs: 3000);
        var match = Regex.Match(output, @"[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}");
        return match.Success ? match.Value : null;
    }

    private async Task ActivateUltimatePerformanceAsync()
    {
        const string script = @"$base='e9a42b02-d5df-448d-aa00-03f14749eb61'; $list=(powercfg /list | Out-String); $guid=[regex]::Match($list,'[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}\s+\(Ultimate Performance\)').Value; if(-not $guid){$dup=(powercfg /duplicatescheme $base | Out-String); $guid=[regex]::Match($dup,'[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}').Value}; if($guid){powercfg /setactive $guid}";
        await RunPowerShellAsync(script, true);
    }

    private async void HighPerformance_Click(object sender, RoutedEventArgs e)
    {
        _toastManager.Show("Ativando o plano de alto desempenho do Windows; o consumo de energia pode aumentar.", true);
        await RunCommandAsync("powercfg.exe", "/setactive SCHEME_MIN", false);
        await RefreshPowerPlanAsync();
        SetStatus("Plano de alto desempenho solicitado");
        _toastManager.Show("Plano de energia atualizado: " + PowerMode.Text);
    }

    private Border BuildEnergySection()
    {
        var section = new Border { Background = ThemeBrush("ThemeSurface", "#FFFFFF"), BorderBrush = ThemeBrush("ThemeBorderSubtle", "#E4E4E9"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 12), Tag = "Energy" };
        var stack = new StackPanel();
        var header = new Grid(); header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new StackPanel(); title.Children.Add(new TextBlock { Text = "GERENCIAMENTO DE ENERGIA", Foreground = ThemeBrush("ThemeTextStrong", "#252529"), FontSize = 12, FontWeight = FontWeights.SemiBold }); title.Children.Add(new TextBlock { Text = "Esquemas reais do Windows, powercfg e estado de hibernação.", Foreground = ThemeBrush("ThemeTextMuted", "#99999E"), FontSize = 10 }); Grid.SetColumn(title, 0); header.Children.Add(title);
        var refresh = new Button { Content = "Atualizar", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(9, 5, 9, 5) }; refresh.Click += RefreshPowerPlans_Click; Grid.SetColumn(refresh, 1); header.Children.Add(refresh); stack.Children.Add(header);
        stack.Children.Add(new TextBlock { Text = "SEUS ESQUEMAS", Foreground = ThemeBrush("ThemeTextMuted", "#99999E"), FontSize = 10, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 6) });
        _optimizationPowerPlansHost = new StackPanel(); stack.Children.Add(_optimizationPowerPlansHost);
        var hibernation = new Border { Background = ThemeBrush("ThemeSurfaceAlt", "#F4F5F7"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Margin = new Thickness(0, 10, 0, 0) };
        var hGrid = new Grid(); hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var hText = new StackPanel(); hText.Children.Add(new TextBlock { Text = "Hibernação", Foreground = ThemeBrush("ThemeTextStrong", "#252529"), FontSize = 12 }); hText.Children.Add(new TextBlock { Text = "powercfg /h on ou /h off · estado lido do Registro", Foreground = ThemeBrush("ThemeTextMuted", "#99999E"), FontSize = 10 }); hGrid.Children.Add(hText);
        var hToggle = new ToggleButton { Style = (Style)FindResource("GameToggleSmall"), ToolTip = "Lê e altera HKLM\\SYSTEM\\CurrentControlSet\\Control\\Power\\HibernateEnabled via powercfg." }; hToggle.Checked += HibernateToggle_Changed; hToggle.Unchecked += HibernateToggle_Changed; _optimizationHibernateToggle = hToggle; Grid.SetColumn(hToggle, 1); hGrid.Children.Add(hToggle); hibernation.Child = hGrid; stack.Children.Add(hibernation);
        stack.Children.Add(new TextBlock { Text = "PRESETS OFICIAIS DO WINDOWS", Foreground = ThemeBrush("ThemeTextMuted", "#99999E"), FontSize = 10, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 5) });
        var presets = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var preset in new[] { ("Equilibrado", "Balanced"), ("Alto desempenho", "HighPerformance"), ("Economia", "PowerSaver") })
        {
            var presetButton = new Button { Content = preset.Item1, Tag = preset.Item2, Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(0, 0, 6, 0), ToolTip = "Ativa um esquema oficial retornado pelo powercfg." };
            presetButton.Click += ApplyEnergyPreset_Click; presets.Children.Add(presetButton);
        }
        stack.Children.Add(presets);
        var unsupportedEnergy = new Border { Background = ThemeBrush("ThemeSurfaceAlt", "#F4F5F7"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Margin = new Thickness(0, 9, 0, 0) };
        var unsupportedText = new StackPanel(); unsupportedText.Children.Add(new TextBlock { Text = "NVIDIA P-States / Limitação de energia", Foreground = ThemeBrush("ThemeTextStrong", "#252529"), FontSize = 11, FontWeight = FontWeights.SemiBold }); unsupportedText.Children.Add(new TextBlock { Text = "Dependem do driver e do modelo da GPU. Sem API documentada e perfil Nvidia real, nenhuma chave é alterada.", Foreground = ThemeBrush("ThemeTextMuted", "#99999E"), FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) }); unsupportedEnergy.Child = unsupportedText; stack.Children.Add(unsupportedEnergy);
        var unlock = new Button { Content = "Desbloquear opções avançadas", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(10, 5, 10, 5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 7, 0, 0) }; unlock.Click += UnlockPowerOptions_Click; stack.Children.Add(unlock);
        section.Child = stack; return section;
    }

    private async Task RefreshPowerPlansAsync()
    {
        var plansHost = _optimizationPowerPlansHost ?? PowerPlansHost;
        if (plansHost is null || _synchronizingEnergyUi) return;
        try
        {
            var plans = await _powerPlanService.ReadPlansAsync();
            var hibernate = await _powerPlanService.ReadHibernateEnabledAsync();
            _synchronizingEnergyUi = true;
            plansHost.Children.Clear();
            if (plans.Count == 0) plansHost.Children.Add(new TextBlock { Text = "Nenhum esquema retornado pelo Windows.", Foreground = ThemeBrush("ThemeTextMuted", "#99999E"), FontSize = 11, Margin = new Thickness(0, 4, 0, 0) });
            foreach (var plan in plans)
            {
                var row = new Border { Background = ThemeBrush("ThemeSurface", "#FFFFFF"), BorderBrush = ThemeBrush("ThemeBorderSubtle", "#E4E4E9"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 6) };
                var grid = new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var text = new StackPanel(); text.Children.Add(new TextBlock { Text = plan.Name, Foreground = ThemeBrush("ThemeTextStrong", "#252529"), FontSize = 12, FontWeight = FontWeights.SemiBold });
                text.Children.Add(new TextBlock { Text = plan.IsActive ? "Esquema ativo" : plan.Guid, Foreground = plan.IsActive ? new SolidColorBrush(Color.FromRgb(43, 154, 103)) : ThemeBrush("ThemeTextMuted", "#99999E"), FontSize = 10, Margin = new Thickness(0, 2, 0, 0) });
                grid.Children.Add(text);
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                var choose = new Button { Content = "Escolher", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(8, 4, 8, 4), IsEnabled = !plan.IsActive, Tag = plan.Guid }; choose.Click += PowerPlanChoose_Click;
                var delete = new Button { Content = "Excluir", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(6, 0, 0, 0), IsEnabled = !plan.IsActive, Tag = plan.Guid }; delete.Click += PowerPlanDelete_Click;
                actions.Children.Add(choose); actions.Children.Add(delete); Grid.SetColumn(actions, 1); grid.Children.Add(actions); row.Child = grid; plansHost.Children.Add(row);
            }
            if (hibernate.HasValue)
            {
                if (_optimizationHibernateToggle is not null) _optimizationHibernateToggle.IsChecked = hibernate.Value;
                if (HibernateToggle is not null) HibernateToggle.IsChecked = hibernate.Value;
            }
            _synchronizingEnergyUi = false;
        }
        catch (Exception exception) { _toastManager.Show("Falha ao listar esquemas: " + exception.Message, true); }
        finally { _synchronizingEnergyUi = false; }
    }

    private async void PowerPlanChoose_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string guid) return;
        var result = await _powerPlanService.SetActiveAsync(guid); _toastManager.Show(result.Message, !result.Success); if (result.Success) await RefreshPowerPlansAsync();
    }

    private async void PowerPlanDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string guid) return;
        var result = await _powerPlanService.DeleteAsync(guid); _toastManager.Show(result.Message, !result.Success); if (result.Success) await RefreshPowerPlansAsync();
    }

    private async void RefreshPowerPlans_Click(object sender, RoutedEventArgs e) => await RefreshPowerPlansAsync();

    private async void ApplyEnergyPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string preset) return;
        var result = await _powerPlanService.ApplyPresetAsync(preset);
        _toastManager.Show(result.Message, !result.Success);
        if (result.Success) await RefreshPowerPlansAsync();
    }

    private async void HibernateToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingEnergyUi || sender is not ToggleButton toggle) return;
        var result = await _powerPlanService.SetHibernateAsync(toggle.IsChecked == true); _toastManager.Show(result.Message, !result.Success);
        if (!result.Success) { _synchronizingEnergyUi = true; toggle.IsChecked = toggle.IsChecked != true; _synchronizingEnergyUi = false; }
    }

    private async void UnlockPowerOptions_Click(object sender, RoutedEventArgs e)
    {
        await RunCommandAsync("powercfg.exe", "/attributes SUB_PROCESSOR CPMINCORES -ATTRIB_HIDE", true); _toastManager.Show("Comando de desbloqueio de opções avançadas enviado ao Windows.");
    }
}
