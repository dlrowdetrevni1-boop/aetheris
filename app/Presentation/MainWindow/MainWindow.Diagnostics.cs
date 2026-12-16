using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace DlrowOptimizer;

/// <summary>
/// Diagnóstico: as leituras deste computador e o relatório em texto. Nada nesta tela altera o
/// Windows; os dois botões só gravam arquivos na pasta de dados do Aetheris.
/// </summary>
public partial class MainWindow
{
    private sealed record DiagnosticBaselineValue(bool Available, bool Optimized);

    private static readonly JsonSerializerOptions DiagnosticJsonOptions = new() { WriteIndented = true };

    private string? _lastDiagnosticReportPath;

    private static string DiagnosticDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlrowOptimizer",
        "reports");

    private static string DiagnosticBaselinePath => Path.Combine(DiagnosticDirectory, "baseline.json");

    private async void RefreshDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        await RefreshMetricsAsync();
        await UpdateSystemLabelsAsync();
        await RefreshPowerPlanAsync();
        ShowDiagnosticBaselineStatus();
        SetStatus("Diagnóstico atualizado");
    }

    /// <summary>Diz se há um estado guardado e de quando ele é.</summary>
    private void ShowDiagnosticBaselineStatus()
    {
        try
        {
            DiagBaselineStatus.Text = File.Exists(DiagnosticBaselinePath)
                ? DisplayCulture.Format($"Guardado em {File.GetLastWriteTime(DiagnosticBaselinePath):dd/MM/yyyy 'às' HH:mm}.")
                : "Nenhum estado guardado ainda.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DiagBaselineStatus.Text = "O estado guardado não pôde ser lido.";
        }
    }

    private async void SaveDiagnosticBaseline_Click(object sender, RoutedEventArgs e)
    {
        DiagBaselineButton.IsEnabled = false;
        try
        {
            var snapshot = await _stateInspector.ReadAsync();
            var baseline = snapshot.Items.ToDictionary(
                pair => pair.Key.ToString(),
                pair => new DiagnosticBaselineValue(pair.Value.IsAvailable, pair.Value.IsOptimized));
            Directory.CreateDirectory(DiagnosticDirectory);
            await File.WriteAllTextAsync(DiagnosticBaselinePath, JsonSerializer.Serialize(baseline, DiagnosticJsonOptions), Encoding.UTF8);
            ShowDiagnosticBaselineStatus();
            _toastManager.Show("Estado dos ajustes guardado.");
        }
        catch (Exception exception)
        {
            AppLogger.Error("Falha ao guardar o estado dos ajustes.", exception);
            DiagBaselineStatus.Text = "O estado não foi guardado. O registro do Aetheris tem os detalhes.";
            _toastManager.Show("O estado dos ajustes não foi guardado.", true);
        }
        finally
        {
            DiagBaselineButton.IsEnabled = true;
        }
    }

    private async void ExportDiagnosticReport_Click(object sender, RoutedEventArgs e)
    {
        DiagExportButton.IsEnabled = false;
        DiagReportStatus.Text = "Gerando o relatório";
        DiagReportStatus.Visibility = Visibility.Visible;
        try
        {
            var snapshot = await _stateInspector.ReadAsync();
            var comparison = await DescribeBaselineChangesAsync(snapshot);
            var report = BuildDiagnosticReport(snapshot, comparison);

            Directory.CreateDirectory(DiagnosticDirectory);
            var path = Path.Combine(DiagnosticDirectory, $"diagnostic-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            await File.WriteAllTextAsync(path, report, Encoding.UTF8);

            _lastDiagnosticReportPath = path;
            DiagReportStatus.Text = $"Salvo em {path}";
            DiagShowReportButton.Visibility = Visibility.Visible;
            _toastManager.Show("Relatório de diagnóstico exportado.");
            SetStatus("Relatório de diagnóstico exportado");
        }
        catch (Exception exception)
        {
            AppLogger.Error("Falha ao exportar o relatório de diagnóstico.", exception);
            DiagReportStatus.Text = "O relatório não foi exportado. O registro do Aetheris tem os detalhes.";
            _toastManager.Show("O relatório não foi exportado.", true);
        }
        finally
        {
            DiagExportButton.IsEnabled = true;
        }
    }

    private void ShowDiagnosticReport_Click(object sender, RoutedEventArgs e)
    {
        if (_lastDiagnosticReportPath is { } path) OpenUri("explorer.exe", $"/select,\"{path}\"");
    }

    /// <summary>Quantos ajustes mudaram desde o estado guardado; nulo quando não há estado guardado.</summary>
    private static async Task<string?> DescribeBaselineChangesAsync(SystemStateSnapshot snapshot)
    {
        if (!File.Exists(DiagnosticBaselinePath)) return null;

        DateTime saved;
        Dictionary<string, DiagnosticBaselineValue>? baseline;
        try
        {
            saved = File.GetLastWriteTime(DiagnosticBaselinePath);
            baseline = JsonSerializer.Deserialize<Dictionary<string, DiagnosticBaselineValue>>(
                await File.ReadAllTextAsync(DiagnosticBaselinePath, Encoding.UTF8));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // Um estado guardado ilegível não pode impedir o relatório; ele só deixa de ser comparado.
            AppLogger.Warning("Estado guardado dos ajustes ilegível", exception.Message);
            return "O estado guardado não pôde ser lido, então não há comparação.";
        }

        if (baseline is null) return null;

        var changed = snapshot.Items.Count(item =>
            baseline.TryGetValue(item.Key.ToString(), out var before) &&
            (before.Available != item.Value.IsAvailable || before.Optimized != item.Value.IsOptimized));
        var when = DisplayCulture.Format($"{saved:dd/MM/yyyy 'às' HH:mm}");
        return changed switch
        {
            0 => $"Nenhum ajuste mudou desde o estado guardado em {when}.",
            1 => $"1 ajuste mudou desde o estado guardado em {when}.",
            _ => $"{changed} ajustes mudaram desde o estado guardado em {when}."
        };
    }

    private string BuildDiagnosticReport(SystemStateSnapshot snapshot, string? comparison)
    {
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
        var report = new StringBuilder();
        report.AppendLine(version is null ? "Aetheris, relatório de diagnóstico" : $"Aetheris {version}, relatório de diagnóstico");
        report.AppendLine(DisplayCulture.Format($"Gerado em {DateTimeOffset.Now:dd/MM/yyyy HH:mm:ss zzz}"));
        report.AppendLine();

        report.AppendLine("Computador");
        report.AppendLine($"  Nome: {Environment.MachineName}");
        report.AppendLine($"  Usuário: {Environment.UserName}");
        report.AppendLine($"  Windows: {DiagOs.Text}");
        report.AppendLine($"  Processador: {DiagCpu.Text}");
        report.AppendLine($"  Processadores lógicos: {Environment.ProcessorCount}");
        report.AppendLine($"  Placa de vídeo: {DiagGpu.Text}");
        report.AppendLine($"  Memória: {DiagRam.Text}");
        report.AppendLine($"  Disco do sistema: {DiagDisk.Text}");
        report.AppendLine($"  Plano de energia: {DiagPower.Text}");
        report.AppendLine();

        report.AppendLine("Estado dos ajustes");
        if (comparison is not null) report.AppendLine($"  {comparison}");
        foreach (var item in snapshot.Items.OrderBy(pair => pair.Key.ToString(), StringComparer.Ordinal))
        {
            var state = !item.Value.IsAvailable ? "indisponível" : item.Value.IsOptimized ? "ativo" : "inativo";
            report.AppendLine($"  {item.Key}: {state}. {item.Value.Detail}");
        }

        report.AppendLine();
        report.AppendLine("Últimas alterações feitas pelo Aetheris");
        report.AppendLine($"  Arquivo: {SystemChangeLog.GetPath()}");
        var entries = SystemChangeLog.ReadRecent();
        if (entries.Count == 0) report.AppendLine("  Nenhuma alteração registrada.");
        foreach (var entry in entries) report.AppendLine($"  {entry}");

        report.AppendLine();
        report.AppendLine("Gerar este relatório não altera o Windows.");
        return report.ToString();
    }
}
