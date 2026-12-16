using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DlrowOptimizer;

public partial class MainWindow
{
    private bool _homeRestorePointCreated;

    /// <summary>As leituras de estado da abertura terminaram, com ou sem resultado.</summary>
    private bool _homeStateRead;

    private void MarkHomeStateRead()
    {
        if (_homeStateRead) return;
        _homeStateRead = true;
        UpdateHomeScoreCard();
    }

    private void UpdateHomeScoreCard()
    {
        var availableLegacy = _optimizationSnapshot?.Items.Values.Count(state => state.IsAvailable) ?? 0;
        var optimizedLegacy = _optimizationSnapshot?.Items.Values.Count(state => state.IsAvailable && state.IsOptimized) ?? 0;
        var availableController = _controllerStatuses.Values.Count(status => status.Available);
        var enabledController = _controllerStatuses.Values.Count(status => status.Available && status.Enabled);
        var totalAvailable = availableLegacy + availableController;
        var totalApplied = optimizedLegacy + enabledController;
        // Só há número quando as duas leituras terminaram: metade da conta não vai para a tela.
        var dataReady = _homeStateRead && totalAvailable > 0;

        HomeScoreValue.Text = dataReady ? "OK" : "N/D";
        HomeScoreLabel.Text = !_homeStateRead ? "Lendo o estado do Windows"
            : totalAvailable == 0 ? "O estado dos ajustes não foi lido"
            : totalApplied == 0 ? "Nenhum ajuste aplicado ainda"
            : totalApplied == 1 ? "1 ajuste ativo, confirmado pelo Windows"
            : $"{totalApplied} ajustes ativos, confirmados pelo Windows";

        HomeScoreDetail.Text = dataReady
            ? "Cada ajuste é conferido no próprio sistema depois de aplicado e pode ser desfeito a qualquer momento."
            : _homeStateRead
                ? "O Windows não respondeu às leituras de estado. As medições de hardware abaixo continuam reais."
                : "As medições de hardware abaixo já são reais.";

        if (TryFindResource("ThemeAccent") is Brush accentBrush)
            HomeScoreArc.Stroke = accentBrush;

        HomeScoreArc.Data = dataReady ? BuildRingArcGeometry(59, 59, 54, 359.9) : null;
    }

    private static Geometry BuildRingArcGeometry(double centerX, double centerY, double radius, double sweepDegrees)
    {
        sweepDegrees = Math.Clamp(sweepDegrees, 0.01, 359.99);
        const double startAngle = -90.0;
        var endAngle = startAngle + sweepDegrees;
        var startPoint = PointOnCircle(centerX, centerY, radius, startAngle);
        var endPoint = PointOnCircle(centerX, centerY, radius, endAngle);
        var isLargeArc = sweepDegrees > 180.0;

        var figure = new PathFigure { StartPoint = startPoint, IsClosed = false };
        figure.Segments.Add(new ArcSegment(endPoint, new Size(radius, radius), 0, isLargeArc, SweepDirection.Clockwise, true));
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    private static Point PointOnCircle(double centerX, double centerY, double radius, double angleDegrees)
    {
        var angleRad = Math.PI * angleDegrees / 180.0;
        return new Point(centerX + radius * Math.Cos(angleRad), centerY + radius * Math.Sin(angleRad));
    }

    private async void OptimizeAllFromHome_Click(object sender, RoutedEventArgs e)
    {
        await SwitchPageAsync(nameof(OptimizationPage));
        SetActiveOptimizationCategory("Basic", animate: false);
        // A troca de página dispara uma releitura do Windows. O perfil só é marcado depois
        // dela; marcado antes, a releitura devolveria os interruptores ao estado atual.
        await RefreshOptimizationControllerStateAsync();
        OptimizedProfile_Click(sender, e);
        _toastManager.Show("Perfil Otimizado marcado. Revise a lista e aplique.");
    }

    private void UpdateHomeHardwareCards(HardwareTelemetrySnapshot snapshot)
    {
        HomeCpuName.Text = snapshot.CpuName;
        HomeCpuUsage.Text = snapshot.CpuUsage is double cpu ? $"{cpu:0}%" : "n/d";
        HomeCpuUsageProgress.Value = snapshot.CpuUsage ?? 0;
        HomeCpuClock.Text = $"Clock: {snapshot.CpuClock}";
        HomeCpuTemperature.Text = snapshot.CpuTemperature;

        HomeGpuName.Text = snapshot.GpuName;
        HomeGpuUsage.Text = snapshot.GpuUsageAvailable ? $"{snapshot.GpuUsage:0}%" : "n/d";
        HomeGpuUsageProgress.Value = snapshot.GpuUsage;
        HomeGpuClock.Text = $"Clock: {snapshot.GpuClock}";
        HomeGpuTemperature.Text = snapshot.GpuTemperature;
    }

    private void UpdateHomeAppliedTweaksCard()
    {
        var controllerActive = _controllerStatuses.Values.Count(status => status.Available && status.Enabled);
        var legacyActive = _optimizationSnapshot?.Items.Values.Count(state => state.IsAvailable && state.IsOptimized) ?? 0;
        var total = controllerActive + legacyActive;
        AppliedTweaksValue.Text = total.ToString("N0");
        AppliedTweaksDetail.Text = total == 0
            ? "Nenhum ajuste adicional confirmado"
            : "estados confirmados no Windows";
    }

    private void UpdateHomePowerCard()
    {
        HomePowerModeValue.Text = PowerMode.Text;
        HomePowerModeDetail.Text = "Plano ativo do Windows";
    }

    private async void OpenOptimizationFromHome_Click(object sender, RoutedEventArgs e)
    {
        await SwitchPageAsync(nameof(OptimizationPage));
        SetActiveOptimizationCategory("Basic", animate: true);
    }

    private async void OpenCleanupFromHome_Click(object sender, RoutedEventArgs e)
    {
        await SwitchPageAsync(nameof(OptimizationPage));
        SetActiveOptimizationCategory("Cleanup", animate: true);
        _ = RefreshCleanupSizesAsync();
    }

    private void MarkHomeRestorePointCreated(bool success, string message)
    {
        HomeBackupStatusValue.Text = success ? "Criado" : "Não criado";
        HomeBackupStatusDetail.Text = success ? "Use-o como ponto de retorno antes de outras alterações." : message;
        if (success && !_homeRestorePointCreated)
        {
            _homeRestorePointCreated = true;
            UpdateHomeScoreCard();
        }
    }
}
