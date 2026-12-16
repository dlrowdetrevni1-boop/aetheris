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

    /// <summary>
    /// Aba Energia: os planos que o Windows tem, um atalho para os planos oficiais e as
    /// duas opções de energia do sistema. Tudo direto sobre o fundo, separado por título e fio.
    /// </summary>
    private StackPanel BuildEnergySection()
    {
        var section = new StackPanel { Tag = "Energy" };

        var header = new Grid();
        header.Children.Add(new TextBlock { Text = "Planos de energia", Style = (Style)FindResource("SectionTitle"), VerticalAlignment = VerticalAlignment.Center });
        var refresh = new Button { Content = "Atualizar", Style = (Style)FindResource("QuietButton"), HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetName(refresh, "Atualizar planos de energia");
        refresh.Click += RefreshPowerPlans_Click;
        header.Children.Add(refresh);
        section.Children.Add(header);

        _optimizationPowerPlansHost = new StackPanel();
        section.Children.Add(_optimizationPowerPlansHost);

        section.Children.Add(new TextBlock { Text = "Ativar um plano oficial", Style = (Style)FindResource("SectionTitle"), Margin = new Thickness(0, 34, 0, 0) });
        section.Children.Add(new TextBlock { Text = "Recria e ativa um dos planos padrão do Windows.", Style = (Style)FindResource("SectionLead") });
        var presets = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var (label, preset) in new[] { ("Equilibrado", "Balanced"), ("Alto desempenho", "HighPerformance"), ("Economia de energia", "PowerSaver") })
        {
            var presetButton = new Button { Content = label, Tag = preset, Style = (Style)FindResource("SecondaryButton"), Margin = new Thickness(0, 0, 8, 0) };
            presetButton.Click += ApplyEnergyPreset_Click;
            presets.Children.Add(presetButton);
        }
        section.Children.Add(presets);

        section.Children.Add(new TextBlock { Text = "Sistema", Style = (Style)FindResource("SectionTitle"), Margin = new Thickness(0, 34, 0, 4) });

        var hibernate = new ToggleButton { Style = (Style)FindResource("ToggleSwitch"), ToolTip = "Lido e alterado pelo powercfg (HibernateEnabled)." };
        AutomationProperties.SetName(hibernate, "Hibernação");
        hibernate.Checked += HibernateToggle_Changed;
        hibernate.Unchecked += HibernateToggle_Changed;
        _optimizationHibernateToggle = hibernate;
        var hibernateRow = CreateOptionRow("Hibernação", "Guarda a sessão no disco ao desligar. Desligada, a inicialização rápida do Windows também deixa de funcionar.", hibernate, out _, out var hibernateState);
        hibernateState.Visibility = Visibility.Collapsed;
        hibernateRow.MouseLeftButtonUp += (_, args) =>
        {
            if (args.OriginalSource is ToggleButton) return;
            hibernate.IsChecked = hibernate.IsChecked != true;
            args.Handled = true;
        };
        section.Children.Add(hibernateRow);

        var unlock = new Button { Content = "Liberar", Style = (Style)FindResource("SecondaryButton") };
        AutomationProperties.SetName(unlock, "Liberar o ajuste de núcleos mínimos");
        unlock.Click += UnlockPowerOptions_Click;
        section.Children.Add(CreateListRow("Mostrar o ajuste de núcleos mínimos", "Libera, nas opções de energia avançadas do Windows, o item que define quantos núcleos ficam sempre ativos.", unlock));
        return section;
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
            if (plans.Count == 0) plansHost.Children.Add(new TextBlock { Text = "O Windows não retornou nenhum plano de energia.", Style = (Style)FindResource("RowDetail"), Margin = new Thickness(0, 12, 0, 0) });
            foreach (var plan in plans)
            {
                // O plano em uso não tem ações: ativar de novo ou excluir não faz sentido.
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                if (plan.IsActive)
                {
                    actions.Children.Add(new TextBlock { Text = "Em uso", Style = (Style)FindResource("RowState"), Foreground = ThemeBrush("ThemeAccent", "#AEB9FF"), Margin = new Thickness(0) });
                }
                else
                {
                    var choose = new Button { Content = "Usar", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(12, 6, 12, 6), Tag = plan.Guid };
                    AutomationProperties.SetName(choose, $"Usar o plano {plan.Name}");
                    choose.Click += PowerPlanChoose_Click;
                    var delete = new Button { Content = "Excluir", Style = (Style)FindResource("QuietButton"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(4, 0, 0, 0), Tag = plan };
                    AutomationProperties.SetName(delete, $"Excluir o plano {plan.Name}");
                    delete.Click += PowerPlanDelete_Click;
                    actions.Children.Add(choose);
                    actions.Children.Add(delete);
                }
                plansHost.Children.Add(CreateListRow(plan.Name, string.Empty, actions));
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
        if (sender is not Button button || button.Tag is not PowerPlanEntry plan) return;
        if (!CleanConfirmationDialog.Confirm(this, "Excluir plano de energia?", $"O plano {plan.Name} será removido do Windows. Para tê-lo de volta será preciso criá-lo de novo."))
            return;
        var result = await _powerPlanService.DeleteAsync(plan.Guid); _toastManager.Show(result.Message, !result.Success); if (result.Success) await RefreshPowerPlansAsync();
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
