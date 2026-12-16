using System.Windows;

namespace DlrowOptimizer;

/// <summary>
/// Tela inicial: a frase de estado do topo e os dados deste computador. Os quatro números
/// grandes são preenchidos pelas medições de <see cref="RefreshMetricsAsync"/>.
/// </summary>
public partial class MainWindow
{
    /// <summary>As leituras de estado da abertura terminaram, com ou sem resultado.</summary>
    private bool _homeStateRead;

    private void MarkHomeStateRead()
    {
        if (_homeStateRead) return;
        _homeStateRead = true;
        UpdateHomeHeadline();
    }

    /// <summary>
    /// Os ajustes que a tela Otimizações mostra neste Windows e quantos deles estão ativos:
    /// as linhas de Essenciais e as de Personalização, Privacidade e Kernel. É a mesma lista
    /// que o relatório de diagnóstico grava.
    /// </summary>
    private (int Shown, int Active) CountOptimizationTweaks()
    {
        var essentials = _controllerStatuses.Values
            .Where(status => status.Available && !_unavailableOptimizationOptions.Contains(status.OptionKey))
            .ToList();
        var others = _customizationRows.Keys
            .Select(key => _customizationStatuses.GetValueOrDefault(key))
            .OfType<CustomizationStatus>()
            .Where(status => status.Available)
            .ToList();
        return (essentials.Count + others.Count,
            essentials.Count(status => status.Enabled) + others.Count(status => status.Enabled));
    }

    /// <summary>
    /// A frase do topo da tela inicial. Só há número quando as duas leituras de ajustes
    /// terminaram com resultado: metade da conta não vai para a tela.
    /// </summary>
    private void UpdateHomeHeadline()
    {
        if (!_homeStateRead)
        {
            HomeHeadline.Text = "Lendo o estado do Windows";
            HomeHeadlineDetail.Text = "As medições abaixo já vêm direto do sistema.";
            return;
        }

        var (shown, active) = CountOptimizationTweaks();
        if (_controllerStatuses.Count == 0 || _customizationStatuses.Count == 0 || shown == 0)
        {
            HomeHeadline.Text = "O estado dos ajustes não foi lido";
            HomeHeadlineDetail.Text = "O Windows não respondeu à leitura dos ajustes. As medições abaixo continuam valendo.";
            return;
        }

        HomeHeadline.Text = active switch
        {
            0 => "Nenhum ajuste ativo",
            1 => "1 ajuste ativo",
            _ => $"{active} ajustes ativos"
        };
        HomeHeadlineDetail.Text = active == 0
            ? $"Nenhum dos {shown} ajustes da tela Otimizações está ligado neste Windows."
            : $"Estado lido do Windows, entre os {shown} ajustes da tela Otimizações. Cada um se desfaz na própria linha.";
    }

    private void UpdateHomeHardware(HardwareTelemetrySnapshot snapshot)
    {
        HomeCpuName.Text = snapshot.CpuName;
        HomeGpuName.Text = snapshot.GpuName;
        HomeGpuUsage.Text = snapshot.GpuUsageAvailable ? $"{snapshot.GpuUsage:0}%" : "n/d";
        HomeGpuUsageProgress.Value = snapshot.GpuUsage;
    }

    private async void OpenOptimizationFromHome_Click(object sender, RoutedEventArgs e)
    {
        await SwitchPageAsync(nameof(OptimizationPage));
        SetActiveOptimizationCategory("Basic", animate: true);
    }
}
