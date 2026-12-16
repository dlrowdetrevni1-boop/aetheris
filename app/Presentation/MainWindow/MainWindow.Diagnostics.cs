using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>
/// Diagnóstico: as leituras deste computador e o relatório em texto. Nada nesta tela altera o
/// Windows; os dois botões só gravam arquivos na pasta de dados do Aetheris.
/// </summary>
public partial class MainWindow
{
    private sealed record DiagnosticBaselineValue(bool Available, bool Optimized);

    /// <summary>
    /// Um ajuste da tela Otimizações como o relatório o descreve. <see cref="Key"/> leva a aba
    /// como prefixo, porque as duas fontes de ajustes têm chaves independentes.
    /// </summary>
    private sealed record DiagnosticTweak(string Key, string Group, string Title, bool Available, bool Enabled, string State);

    private const string MenuDelayOption = "ContextMenuDelay";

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
            var tweaks = await ReadDiagnosticTweaksAsync();
            var baseline = tweaks.ToDictionary(
                tweak => tweak.Key,
                tweak => new DiagnosticBaselineValue(tweak.Available, tweak.Enabled),
                StringComparer.Ordinal);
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
            var tweaks = await ReadDiagnosticTweaksAsync();
            var comparison = await DescribeBaselineChangesAsync(tweaks);
            var report = BuildDiagnosticReport(tweaks, comparison);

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

    /// <summary>
    /// Lê do Windows, agora, o estado de todos os ajustes da tela Otimizações: os da aba
    /// Essenciais pelo controlador de otimizações e os das abas Personalização, Privacidade e
    /// Kernel pelo de personalização. Os títulos são os mesmos que a tela mostra.
    /// </summary>
    private async Task<IReadOnlyList<DiagnosticTweak>> ReadDiagnosticTweaksAsync()
    {
        var tweaks = new List<DiagnosticTweak>();

        foreach (var status in await _optimizationController.GetAllOptimizationStatusAsync())
        {
            var available = status.Available && !_unavailableOptimizationOptions.Contains(status.OptionKey);
            tweaks.Add(new DiagnosticTweak(
                $"Essenciais/{status.OptionKey}", "Essenciais", ControllerTitle(status.OptionKey),
                available, status.Enabled, DescribeTweakState(available, status.Enabled)));
        }

        var groups = new (string Name, IReadOnlyList<CustomizationOption> Options)[]
        {
            ("Personalização", CustomizationController.PersonalizationOptions),
            ("Privacidade", CustomizationController.PrivacyOptions),
            ("Kernel", CustomizationController.TweaksOptions)
        };
        foreach (var (name, options) in groups)
        {
            var statuses = (await _customizationController.ReadAsync(options)).ToDictionary(status => status.Key, StringComparer.OrdinalIgnoreCase);
            foreach (var option in options)
            {
                if (!statuses.TryGetValue(option.Key, out var status)) continue;
                var state = option.Key == MenuDelayOption && status.Available
                    ? DescribeMenuDelay()
                    : DescribeTweakState(status.Available, status.Enabled);
                tweaks.Add(new DiagnosticTweak($"{name}/{option.Key}", name, option.Title, status.Available, status.Enabled, state));
            }
        }

        return tweaks;
    }

    private static string DescribeTweakState(bool available, bool enabled) =>
        !available ? "indisponível" : enabled ? "ativado" : "desativado";

    /// <summary>O atraso dos menus é um tempo, não um interruptor: o relatório mostra o valor gravado.</summary>
    private static string DescribeMenuDelay()
    {
        var value = RegistryService.ReadString(Registry.CurrentUser, @"Control Panel\Desktop", "MenuShowDelay");
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds)
            ? DisplayCulture.Format($"{milliseconds} ms")
            : "padrão do Windows";
    }

    /// <summary>Quantos ajustes mudaram desde o estado guardado; nulo quando não há estado guardado.</summary>
    private static async Task<string?> DescribeBaselineChangesAsync(IReadOnlyList<DiagnosticTweak> tweaks)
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

        var when = DisplayCulture.Format($"{saved:dd/MM/yyyy 'às' HH:mm}");

        // Um estado guardado por uma versão anterior usa outras chaves; dizer "nada mudou" seria falso.
        if (!tweaks.Any(tweak => baseline.ContainsKey(tweak.Key)))
            return $"O estado guardado em {when} é de uma versão anterior do Aetheris e não pode ser comparado. Guarde o estado de novo.";

        var changed = tweaks.Count(tweak =>
            baseline.TryGetValue(tweak.Key, out var before) &&
            (before.Available != tweak.Available || before.Optimized != tweak.Enabled));
        return changed switch
        {
            0 => $"Nenhum ajuste mudou desde o estado guardado em {when}.",
            1 => $"1 ajuste mudou desde o estado guardado em {when}.",
            _ => $"{changed} ajustes mudaram desde o estado guardado em {when}."
        };
    }

    private string BuildDiagnosticReport(IReadOnlyList<DiagnosticTweak> tweaks, string? comparison)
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

        report.AppendLine("Ajustes de Otimizações, lidos do Windows agora");
        if (comparison is not null) report.AppendLine($"  {comparison}");
        var stateWidth = tweaks.Count == 0 ? 0 : tweaks.Max(tweak => tweak.State.Length);
        foreach (var group in tweaks.GroupBy(tweak => tweak.Group))
        {
            report.AppendLine();
            report.AppendLine($"  {group.Key}");
            foreach (var tweak in group)
                report.AppendLine($"    {tweak.State.PadRight(stateWidth)}  {tweak.Title}");
        }

        report.AppendLine();
        report.AppendLine("Últimas alterações do Aetheris no Registro");
        report.AppendLine($"  Arquivo: {SystemChangeLog.GetPath()}");
        var entries = SystemChangeLog.ReadRecent();
        if (entries.Count == 0) report.AppendLine("  Nenhuma alteração registrada.");
        foreach (var entry in entries) report.AppendLine($"  {FormatChangeLogEntry(entry)}");

        report.AppendLine();
        report.AppendLine("Gerar este relatório não altera o Windows.");
        return report.ToString();
    }

    /// <summary>
    /// Uma linha do registro de alterações (data ISO, tipo e detalhe separados por tabulação)
    /// como frase. Uma linha fora desse formato sai como está, para não esconder nada.
    /// </summary>
    private static string FormatChangeLogEntry(string entry)
    {
        var parts = entry.Split('\t', 3);
        if (parts.Length != 3 ||
            !DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when))
            return entry;

        var action = parts[1] switch
        {
            "registry-write" => "gravado",
            "registry-delete" => "apagado",
            _ => parts[1]
        };
        return DisplayCulture.Format($"{when.LocalDateTime:dd/MM/yyyy HH:mm:ss}  {action}  {parts[2]}");
    }
}
