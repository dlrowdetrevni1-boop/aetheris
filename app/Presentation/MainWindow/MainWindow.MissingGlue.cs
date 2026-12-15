using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using DlrowOptimizer.Presentation.ViewModels;

namespace DlrowOptimizer;

public partial class MainWindow
{
    private bool _riskAccepted = LoadRiskAcceptance();

    private void RiskAccept_Click(object sender, RoutedEventArgs e)
    {
        _riskAccepted = true;
        SaveRiskAcceptance();
        RiskOverlay.Visibility = Visibility.Collapsed;
        RiskOverlay.IsHitTestVisible = false;
        HomeNav.Focus();
    }

    private const string RiskAcceptanceVersion = "1.5.3";

    private static string GetRiskAcceptancePath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Aetheris",
        "terms-accepted.txt");

    private static string GetLegacyRiskAcceptancePath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "dlrow",
        "terms-accepted.txt");

    private static bool LoadRiskAcceptance()
    {
        try
        {
            var currentPath = GetRiskAcceptancePath();
            if (File.Exists(currentPath))
            {
                var content = File.ReadAllText(currentPath).Trim();
                if (string.Equals(content, RiskAcceptanceVersion, StringComparison.Ordinal) ||
                    string.Equals(content, "1.5.2", StringComparison.Ordinal))
                    return true;
            }

            var legacyPath = GetLegacyRiskAcceptancePath();
            if (File.Exists(legacyPath))
            {
                var content = File.ReadAllText(legacyPath).Trim();
                if (string.Equals(content, RiskAcceptanceVersion, StringComparison.Ordinal) ||
                    string.Equals(content, "1.5.2", StringComparison.Ordinal))
                    return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static void SaveRiskAcceptance()
    {
        try
        {
            var path = GetRiskAcceptancePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, RiskAcceptanceVersion);
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.WriteLine($"[dlrow] Não foi possível persistir a aceitação dos termos: {exception.Message}");
        }
    }

    private void BeginOperationProgress(string title, string detail)
    {
        if (DataContext is not MainWindowViewModel viewModel)
            return;

        viewModel.IsBusy = true;
        viewModel.OperationTitle = title;
        viewModel.OperationDetail = detail;
        viewModel.OperationProgress = 0;
        OperationProgressPanel.Visibility = Visibility.Visible;
        OperationProgressPanel.Opacity = 1;
    }

    private void UpdateOperationProgress(double progress, string detail)
    {
        if (DataContext is not MainWindowViewModel viewModel)
            return;

        viewModel.OperationProgress = Math.Clamp(progress, 0, 100);
        viewModel.OperationDetail = detail;
    }

    private async Task CompleteOperationProgressAsync(string title, string detail, bool success)
    {
        if (DataContext is not MainWindowViewModel viewModel)
            return;

        viewModel.OperationTitle = title;
        viewModel.OperationDetail = detail;
        viewModel.OperationProgress = success ? 100 : Math.Clamp(viewModel.OperationProgress, 0, 100);

        await Task.Delay(success ? 450 : 650);

        viewModel.IsBusy = false;
        OperationProgressPanel.Visibility = Visibility.Collapsed;
    }
}
