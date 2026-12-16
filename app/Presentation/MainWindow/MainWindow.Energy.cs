using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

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

    private TextBlock? _optimizationHibernateState;

    private async Task RefreshPowerPlanAsync()
    {
        var plan = await _powerPlanService.ReadActivePlanAsync();
        PowerMode.Text = plan;
        DiagPower.Text = plan;
        ProPowerPlanText.Text = plan;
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

        var hibernate = new ToggleButton { Style = (Style)FindResource("ToggleSwitch") };
        AutomationProperties.SetName(hibernate, "Hibernação");
        hibernate.Checked += HibernateToggle_Changed;
        hibernate.Unchecked += HibernateToggle_Changed;
        _optimizationHibernateToggle = hibernate;
        section.Children.Add(CreateOptionRow("Hibernação", "Guarda a sessão no disco ao desligar. Desligada, a inicialização rápida do Windows também deixa de funcionar.", hibernate, out _, out var hibernateState));
        hibernateState.Text = "Verificando";
        _optimizationHibernateState = hibernateState;

        var unlock = new Button { Content = "Liberar", Style = (Style)FindResource("SecondaryButton") };
        AutomationProperties.SetName(unlock, "Liberar o ajuste de núcleos mínimos");
        unlock.Click += UnlockPowerOptions_Click;
        section.Children.Add(CreateListRow("Mostrar o ajuste de núcleos mínimos", "Libera, nas opções de energia avançadas do Windows, o item que define quantos núcleos ficam sempre ativos.", unlock));
        return section;
    }

    private async Task RefreshPowerPlansAsync()
    {
        if (_optimizationPowerPlansHost is not { } plansHost || _synchronizingEnergyUi) return;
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
            ShowHibernateState(hibernate);
            _synchronizingEnergyUi = false;
        }
        catch (Exception exception) { Notify("Os planos de energia não foram lidos: " + exception.Message, failed: true); }
        finally { _synchronizingEnergyUi = false; }
    }

    private async void PowerPlanChoose_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string guid) return;
        var result = await _powerPlanService.SetActiveAsync(guid); Notify(result.Message, !result.Success); await RefreshPowerPlansAsync();
    }

    private async void PowerPlanDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not PowerPlanEntry plan) return;
        if (!CleanConfirmationDialog.Confirm(this, "Excluir plano de energia?", $"O plano {plan.Name} será removido do Windows. Para tê-lo de volta será preciso criá-lo de novo."))
            return;
        var result = await _powerPlanService.DeleteAsync(plan.Guid); Notify(result.Message, !result.Success); if (result.Success) await RefreshPowerPlansAsync();
    }

    private async void RefreshPowerPlans_Click(object sender, RoutedEventArgs e) => await RefreshPowerPlansAsync();

    private async void ApplyEnergyPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string preset) return;
        var result = await _powerPlanService.ApplyPresetAsync(preset);
        Notify(result.Message, !result.Success);
        // Mesmo sem confirmação o plano pode ter mudado: a lista volta a mostrar o que o Windows tem.
        await RefreshPowerPlansAsync();
    }

    private async void HibernateToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingEnergyUi || sender is not ToggleButton toggle) return;
        var wanted = toggle.IsChecked == true;
        var result = await _powerPlanService.SetHibernateAsync(wanted);
        // A frase de sucesso só sai quando a releitura mostra o estado pedido.
        var read = await _powerPlanService.ReadHibernateEnabledAsync();
        if (!result.Success) Notify(result.Message, failed: true);
        else if (read is null) Notify("O estado da hibernação não pôde ser lido, então a alteração não foi confirmada.", failed: true);
        else if (read != wanted) Notify($"A hibernação continua {(read.Value ? "ativada" : "desativada")}.", failed: true);
        else Notify(result.Message);
        // O interruptor e a palavra ao lado voltam a dizer o que o Windows tem. Sem leitura, um comando
        // recusado devolve o interruptor ao estado de antes; um aceito deixa a linha sem afirmar nada.
        _synchronizingEnergyUi = true;
        ShowHibernateState(read ?? (result.Success ? (bool?)null : !wanted));
        _synchronizingEnergyUi = false;
    }

    /// <summary>Põe o interruptor da hibernação e a palavra ao lado dele no estado lido do Windows.</summary>
    private void ShowHibernateState(bool? enabled)
    {
        if (_optimizationHibernateToggle is not { } toggle || _optimizationHibernateState is not { } state) return;
        if (enabled is not { } value)
        {
            // O Windows não guarda esse valor em toda máquina; sem ele a linha não afirma nada.
            state.Text = "Estado não lido";
            return;
        }
        toggle.IsChecked = value;
        SetRowState(state, value);
    }

    private async void UnlockPowerOptions_Click(object sender, RoutedEventArgs e)
    {
        if (await RunCommandAsync("powercfg.exe", "/attributes SUB_PROCESSOR CPMINCORES -ATTRIB_HIDE", true))
            Notify("O ajuste de núcleos mínimos agora aparece nas opções de energia avançadas do Windows.");
    }
}
