using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using System.Text;
using System.Text.Json;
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
/// Reparo do sistema: integração de UI para SFC e DISM com barras de progresso e cancelamento.
/// Parte de <see cref="MainWindow"/> extraída do monólito original de 2.841 linhas.
/// </summary>
public partial class MainWindow
{
    private sealed record DiagnosticBaselineValue(bool Available, bool Optimized);
    private TextBlock? _diagnosticReportStatus;
    private static string DiagnosticDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlrowOptimizer",
        "reports");
    private static string DiagnosticBaselinePath => Path.Combine(DiagnosticDirectory, "baseline.json");

    private void BuildDiagnosticReportUi()
    {
        var verificationCard = DiagnosticsPage.Children
            .OfType<Border>()
            .FirstOrDefault(border => Grid.GetRow(border) == 1);
        if (verificationCard?.Child is not StackPanel content ||
            content.Children.OfType<Button>().Any(button => button.Tag as string == "ExportDiagnosticReport"))
        {
            return;
        }

        var exportButton = new Button
        {
            Content = "Exportar relatório completo",
            Tag = "ExportDiagnosticReport",
            Style = (Style)FindResource("SecondaryButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(12, 7, 12, 7),
            ToolTip = "Salva um relatório com hardware, Windows e estado das otimizações."
        };
        exportButton.Click += ExportDiagnosticReport_Click;
        content.Children.Add(exportButton);

        var baselineButton = new Button
        {
            Content = "Salvar estado atual como baseline",
            Style = (Style)FindResource("SecondaryButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(12, 7, 12, 7),
            ToolTip = "Guarda uma referência para comparar depois de aplicar otimizações."
        };
        baselineButton.Click += SaveDiagnosticBaseline_Click;
        content.Children.Add(baselineButton);

        _diagnosticReportStatus = new TextBlock
        {
            Text = "O relatório inclui apenas leituras locais e não altera o sistema.",
            Style = (Style)FindResource("SmallLabel"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };
        content.Children.Add(_diagnosticReportStatus);
    }

    private async void SaveDiagnosticBaseline_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var snapshot = await _stateInspector.ReadAsync();
            Directory.CreateDirectory(DiagnosticDirectory);
            var baseline = snapshot.Items.ToDictionary(
                pair => pair.Key.ToString(),
                pair => new DiagnosticBaselineValue(pair.Value.IsAvailable, pair.Value.IsOptimized));
            await File.WriteAllTextAsync(DiagnosticBaselinePath, JsonSerializer.Serialize(baseline, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
            _diagnosticReportStatus!.Text = $"Baseline salvo em {snapshot.CapturedAt:dd/MM/yyyy HH:mm:ss}.";
            _toastManager.Show("Baseline de diagnóstico salvo.");
        }
        catch (Exception exception)
        {
            _diagnosticReportStatus!.Text = $"Falha ao salvar baseline: {exception.Message}";
            _toastManager.Show("Não foi possível salvar o baseline.", true);
        }
    }

    private async void ExportDiagnosticReport_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button) button.IsEnabled = false;
        try
        {
            _diagnosticReportStatus!.Text = "Gerando relatório...";
            var snapshot = await _stateInspector.ReadAsync();
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DlrowOptimizer",
                "reports");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"diagnostic-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            var report = new StringBuilder();
            report.AppendLine("Aetheris - Relatório de diagnóstico");
            report.AppendLine($"Gerado em: {DateTimeOffset.Now:O}");
            report.AppendLine($"Computador: {Environment.MachineName}");
            report.AppendLine($"Usuário: {Environment.UserName}");
            report.AppendLine($"Windows: {Environment.OSVersion.VersionString}");
            report.AppendLine($"Arquitetura: {(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")}");
            report.AppendLine($"Processadores lógicos: {Environment.ProcessorCount}");
            report.AppendLine();
            report.AppendLine("ESTADO DAS OTIMIZAÇÕES");
            if (File.Exists(DiagnosticBaselinePath))
            {
                var baselineText = await File.ReadAllTextAsync(DiagnosticBaselinePath, Encoding.UTF8);
                var baseline = JsonSerializer.Deserialize<Dictionary<string, DiagnosticBaselineValue>>(baselineText);
                var changed = baseline is null
                    ? 0
                    : snapshot.Items.Count(item =>
                        baseline.TryGetValue(item.Key.ToString(), out var before) &&
                        (before.Available != item.Value.IsAvailable || before.Optimized != item.Value.IsOptimized));
                report.AppendLine($"COMPARAÇÃO COM BASELINE: {changed} estado(s) alterado(s)");
                report.AppendLine($"Baseline: {DiagnosticBaselinePath}");
                report.AppendLine();
            }
            foreach (var item in snapshot.Items.OrderBy(pair => pair.Key.ToString()))
            {
                report.AppendLine($"{item.Key}: disponível={item.Value.IsAvailable}; otimizado={item.Value.IsOptimized}; {item.Value.Detail}");
            }

            report.AppendLine();
            report.AppendLine("HISTÓRICO LOCAL");
            report.AppendLine($"Arquivo: {SystemChangeLog.GetPath()}");
            foreach (var entry in SystemChangeLog.ReadRecent())
            {
                report.AppendLine(entry);
            }
            report.AppendLine();
            report.AppendLine("Este relatório é informativo. Nenhuma alteração foi aplicada.");
            await File.WriteAllTextAsync(path, report.ToString(), Encoding.UTF8);
            _diagnosticReportStatus.Text = $"Relatório salvo em: {path}";
            _toastManager.Show("Relatório de diagnóstico exportado.");
            SetStatus("Relatório de diagnóstico exportado");
        }
        catch (Exception exception)
        {
            _diagnosticReportStatus!.Text = $"Falha ao exportar: {exception.Message}";
            _toastManager.Show("Não foi possível exportar o relatório.", true);
        }
        finally
        {
            if (sender is Button exportButton) exportButton.IsEnabled = true;
        }
    }

    private sealed record RepairCatalogEntry(string Category, string Title, string Explanation, string ActionId, bool OpensSettings = false);

    private void BuildRepairCatalogUi()
    {
        if (RepairPage.Children.Count == 0 ||
            RepairPage.Children[0] is not ScrollViewer { Content: StackPanel pageContent }) return;

        var catalog = new Border
        {
            Background = ResolveThemeBrush("ThemeSurface", Color.FromRgb(255, 255, 255)),
            BorderBrush = ResolveThemeBrush("ThemeBorderSubtle", Color.FromRgb(225, 225, 229)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 14, 0, 0)
        };
        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = "CATÁLOGO DE CORREÇÕES",
            Style = (Style)FindResource("SmallLabel"),
            FontWeight = FontWeights.SemiBold
        });
        content.Children.Add(new TextBlock
        {
            Text = "Correções para Windows, aplicativos, jogos e dispositivos",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = ResolveThemeBrush("ThemeTextStrong", Color.FromRgb(17, 17, 17)),
            Margin = new Thickness(0, 8, 0, 0)
        });
        content.Children.Add(new TextBlock
        {
            Text = "Cada ação explica o que será alterado e pede confirmação antes da execução.",
            Style = (Style)FindResource("SmallLabel"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 12)
        });

        var entries = new[]
        {
            new RepairCatalogEntry("Windows", "Reparar componentes do Windows", "Executa DISM RestoreHealth para corrigir a imagem usada pelo Windows Update.", "Dism"),
            new RepairCatalogEntry("Windows", "Verificar arquivos protegidos", "Executa SFC para localizar e substituir arquivos de sistema corrompidos.", "Sfc"),
            new RepairCatalogEntry("Atualizações", "Redefinir o cache do Windows Update", "Reinicia serviços e renomeia o cache local de atualização; o Windows o recria automaticamente.", "ResetWindowsUpdate"),
            new RepairCatalogEntry("Rede", "Limpar cache DNS", "Remove respostas DNS armazenadas localmente para corrigir falhas de resolução.", "FlushDns"),
            new RepairCatalogEntry("Rede", "Redefinir pilha de rede", "Executa reset do Winsock e TCP/IP; a conexão pode ser interrompida e exigir reinicialização.", "ResetNetwork"),
            new RepairCatalogEntry("Armazenamento", "Verificar a unidade do sistema", "Executa CHKDSK em modo de verificação, sem corrigir ou bloquear a unidade automaticamente.", "CheckDisk"),
            new RepairCatalogEntry("Jogos", "Limpar cache de shaders", "Remove o cache de shaders do usuário para corrigir artefatos e recompilações problemáticas.", "ClearShaderCache"),
            new RepairCatalogEntry("Jogos", "Abrir configurações da Game Bar", "Abre as configurações oficiais do Windows para solucionar captura, overlay e atalhos.", "GameBarSettings", true),
            new RepairCatalogEntry("Display", "Redefinir configurações de vídeo", "Abre as configurações oficiais de vídeo para revisar escala, HDR, taxa de atualização e múltiplos monitores.", "DisplaySettings", true),
            new RepairCatalogEntry("Áudio", "Abrir solução de problemas de áudio", "Abre a página oficial de solução de problemas do Windows para dispositivos de saída.", "AudioTroubleshooter", true),
            new RepairCatalogEntry("Dispositivos", "Abrir Bluetooth", "Abre as configurações oficiais para parear novamente ou remover dispositivos Bluetooth.", "BluetoothSettings", true),
            new RepairCatalogEntry("Impressão", "Reiniciar Spooler de Impressão", "Reinicia o serviço de impressão e limpa somente trabalhos presos na fila.", "RestartPrintSpooler"),
            new RepairCatalogEntry("Aplicativos", "Redefinir cache da Microsoft Store", "Executa WSReset para corrigir cache da Store sem remover aplicativos instalados.", "ResetStore"),
            new RepairCatalogEntry("Aplicativos", "Aplicativo Email do Windows · erro 0x80004005", "Abre Aplicativos instalados para reparar ou redefinir o aplicativo sem alterar os demais programas.", "AppsSettings", true),
            new RepairCatalogEntry("Aplicativos", "Aplicativo Fotos e aplicativos Microsoft", "Abre Aplicativos instalados para usar Reparar ou Redefinir no aplicativo selecionado.", "AppsSettings", true),
            new RepairCatalogEntry("Aplicativos", "NVIDIA App, AMD Ryzen Master e G HUB", "Abre Aplicativos instalados para reparar, atualizar ou remover o software pelo desinstalador oficial.", "AppsSettings", true),
            new RepairCatalogEntry("Aplicativos", "Microsoft Office e Microsoft Store", "Abre Aplicativos instalados para iniciar o reparo online ou redefinir o cache do aplicativo.", "AppsSettings", true),
            new RepairCatalogEntry("Dispositivos", "Bluetooth e adição de dispositivos", "Abre as configurações oficiais para remover emparelhamentos antigos e adicionar o dispositivo novamente.", "BluetoothSettings", true),
            new RepairCatalogEntry("Display", "Brilho, frequência e segundo monitor", "Abre as configurações de vídeo para revisar brilho, taxa de atualização e detecção de monitores.", "DisplaySettings", true),
            new RepairCatalogEntry("Sistema", "Monitor de Confiabilidade e Diagnóstico", "Abre ferramentas oficiais do Windows para localizar falhas de aplicativos, drivers e componentes.", "ReliabilityMonitor", true),
            new RepairCatalogEntry("Sistema", "Máquina virtual, SMB1 e componentes opcionais", "Abre Recursos opcionais para revisar componentes instalados; não ativa recursos inseguros automaticamente.", "OptionalFeatures", true),
            new RepairCatalogEntry("Atualizações", "Ambiente de Pré-instalação do Windows", "Abre as opções de recuperação para manutenção avançada; alterações de instalação exigem mídia oficial.", "RecoverySettings", true),
            new RepairCatalogEntry("Sistema", "Abrir Monitor de Confiabilidade", "Abre o histórico de falhas do Windows para identificar aplicativos e drivers problemáticos.", "ReliabilityMonitor", true),
            new RepairCatalogEntry("Sistema", "Abrir recuperação avançada", "Abre as opções oficiais de recuperação e inicialização do Windows.", "RecoverySettings", true)
        };

        string? category = null;
        foreach (var entry in entries)
        {
            if (!string.Equals(category, entry.Category, StringComparison.Ordinal))
            {
                category = entry.Category;
                content.Children.Add(new TextBlock
                {
                    Text = entry.Category.ToUpperInvariant(),
                    Style = (Style)FindResource("SmallLabel"),
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ResolveThemeBrush("ThemeTextMuted", Color.FromRgb(119, 119, 119)),
                    Margin = new Thickness(0, 10, 0, 4)
                });
            }

            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition());
            var card = new Border
            {
                Background = ResolveThemeBrush("ThemeSurface", Color.FromRgb(255, 255, 255)),
                BorderBrush = ResolveThemeBrush("ThemeBorderSubtle", Color.FromRgb(225, 225, 229)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 11, 14, 11)
            };
            var text = new StackPanel();
            text.Children.Add(new TextBlock
            {
                Text = entry.Title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = ResolveThemeBrush("ThemeTextStrong", Color.FromRgb(17, 17, 17))
            });
            text.Children.Add(new TextBlock
            {
                Text = entry.Explanation,
                Style = (Style)FindResource("SmallLabel"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 12, 0)
            });
            row.Children.Add(text);
            var button = new Button
            {
                Content = entry.OpensSettings ? "Abrir" : "Corrigir",
                Tag = entry,
                Style = (Style)FindResource(entry.OpensSettings ? "SecondaryButton" : "PrimaryButton"),
                Padding = new Thickness(10, 6, 10, 6),
                VerticalAlignment = VerticalAlignment.Center
            };
            button.Click += RepairCatalogAction_Click;
            Grid.SetColumn(button, 1);
            row.Children.Add(button);
            card.Child = row;
            content.Children.Add(card);
        }

        catalog.Child = content;
        pageContent.Children.Add(catalog);
    }

    private async void RepairCatalogAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RepairCatalogEntry entry }) return;
        if (entry.OpensSettings)
        {
            ExecuteRepairSettings(entry.ActionId);
            return;
        }

        var confirmation = MessageBox.Show(
            $"{entry.Title}\n\n{entry.Explanation}\n\nDeseja continuar?",
            "Confirmar correção",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes) return;

        SetBusy(true, $"Executando: {entry.Title}");
        try
        {
            var result = await ExecuteRepairActionAsync(entry.ActionId);
            SetStatus(result);
            _toastManager.Show(result, result.Contains("não", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception exception)
        {
            AppLogger.Error($"Falha na correção {entry.ActionId}.", exception);
            _toastManager.Show($"A correção falhou: {exception.Message}", true);
        }
        finally
        {
            SetBusy(false, "Reparo pronto");
        }
    }

    private void ExecuteRepairSettings(string actionId)
    {
        var uri = actionId switch
        {
            "GameBarSettings" => "ms-settings:gaming-gamebar",
            "DisplaySettings" => "ms-settings:display",
            "AudioTroubleshooter" => "ms-settings:troubleshoot",
            "BluetoothSettings" => "ms-settings:bluetooth",
            "AppsSettings" => "ms-settings:appsfeatures",
            "OptionalFeatures" => "ms-settings:optionalfeatures",
            "ReliabilityMonitor" => "perfmon /rel",
            "RecoverySettings" => "ms-settings:recovery",
            _ => "ms-settings:"
        };
        OpenUri(uri);
    }

    private async Task<string> ExecuteRepairActionAsync(string actionId)
    {
        ProcessRunResult result;
        switch (actionId)
        {
            case "Dism":
                await RunRepairAsync(false);
                return "DISM iniciado. Acompanhe o progresso no cartão de imagem do Windows.";
            case "Sfc":
                await RunRepairAsync(true);
                return "SFC iniciado. Acompanhe o progresso no cartão de arquivos do sistema.";
            case "FlushDns":
                result = await ProcessRunner.RunCommandAsync("ipconfig.exe", "/flushdns", elevated: true);
                return result.Success ? "Cache DNS limpo com sucesso." : result.FriendlyMessage;
            case "ResetNetwork":
                result = await ProcessRunner.RunCommandAsync("netsh.exe", "winsock reset", elevated: true);
                if (!result.Success) return result.FriendlyMessage;
                var tcp = await ProcessRunner.RunCommandAsync("netsh.exe", "int ip reset", elevated: true);
                return tcp.Success ? "Pilha de rede redefinida. Reinicie o Windows para concluir." : tcp.FriendlyMessage;
            case "CheckDisk":
                result = await ProcessRunner.RunCommandAsync("chkdsk.exe", $"{Environment.GetEnvironmentVariable("SystemDrive") ?? "C:"} /scan", elevated: true, timeoutMs: 180000);
                return result.Success ? "Verificação da unidade concluída sem alterações automáticas." : result.FriendlyMessage;
            case "ClearShaderCache":
                var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "D3DSCache");
                if (Directory.Exists(cache)) Directory.Delete(cache, true);
                return "Cache de shaders removido. Os jogos o recriarão na próxima execução.";
            case "RestartPrintSpooler":
                result = await ProcessRunner.RunCommandAsync("sc.exe", "stop Spooler", elevated: true);
                var start = await ProcessRunner.RunCommandAsync("sc.exe", "start Spooler", elevated: true);
                return start.Success ? "Spooler de impressão reiniciado." : start.FriendlyMessage;
            case "ResetStore":
                result = await ProcessRunner.RunCommandAsync("wsreset.exe", string.Empty, timeoutMs: 120000);
                return result.Started ? "Cache da Microsoft Store foi redefinido." : result.FriendlyMessage;
            case "ResetWindowsUpdate":
                await ProcessRunner.RunCommandAsync("net.exe", "stop wuauserv", elevated: true);
                await ProcessRunner.RunCommandAsync("net.exe", "stop bits", elevated: true);
                var softwareDistribution = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? "C:\\Windows", "SoftwareDistribution");
                if (Directory.Exists(softwareDistribution)) Directory.Move(softwareDistribution, softwareDistribution + ".dlrow-backup-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
                var startUpdate = await ProcessRunner.RunCommandAsync("net.exe", "start wuauserv", elevated: true);
                var startBits = await ProcessRunner.RunCommandAsync("net.exe", "start bits", elevated: true);
                return startUpdate.Success && startBits.Success ? "Cache do Windows Update redefinido." : "O cache foi redefinido, mas um serviço não pôde ser reiniciado.";
            default:
                return "Correção não reconhecida.";
        }
    }
    private bool _repairSfcRunning;

    private bool _repairDismRunning;

    private async void RunSfc_Click(object sender, RoutedEventArgs e)
    {
        if (_repairSfcRunning) return;
        _toastManager.Show("SFC iniciado em segundo plano. Você pode continuar navegando pelo painel.");
        await RunRepairAsync(true);
    }

    private async void RunDism_Click(object sender, RoutedEventArgs e)
    {
        if (_repairDismRunning) return;
        _toastManager.Show("DISM iniciado em segundo plano. Você pode continuar navegando pelo painel.");
        await RunRepairAsync(false);
    }

    private async Task RunRepairAsync(bool sfc)
    {
        if (sfc)
        {
            if (_repairSfcRunning) return;
            _repairSfcRunning = true;
            RepairSfcButton.IsEnabled = false;
            RepairSfcProgress.Value = 0;
            RepairSfcStatusText.Text = "Executando SFC... 0%";
        }
        else
        {
            if (_repairDismRunning) return;
            _repairDismRunning = true;
            RepairDismButton.IsEnabled = false;
            RepairDismProgress.Value = 0;
            RepairDismStatusText.Text = "Executando DISM HealthCheck... 0%";
        }

        SetBusy(true, sfc ? "Executando SFC em segundo plano..." : "Executando DISM em segundo plano...");
        var progress = new Progress<RepairProgressUpdate>(update =>
        {
            if (sfc)
            {
                RepairSfcProgress.Value = Math.Clamp(update.Percent, 0, 100);
                RepairSfcStatusText.Text = update.Message;
            }
            else
            {
                RepairDismProgress.Value = Math.Clamp(update.Percent, 0, 100);
                RepairDismStatusText.Text = update.Message;
            }
        });

        try
        {
            var result = sfc ? await _repairService.RunSfcAsync(progress) : await _repairService.RunDismAsync(progress);
            if (sfc)
            {
                RepairSfcProgress.Value = 100;
                RepairSfcStatusText.Text = result.Message;
            }
            else
            {
                RepairDismProgress.Value = 100;
                RepairDismStatusText.Text = result.Message;
            }
            _toastManager.Show(result.Message, !result.Success);
        }
        catch (Exception exception)
        {
            var message = $"Falha no reparo {(sfc ? "SFC" : "DISM")}: {exception.Message}";
            if (sfc) RepairSfcStatusText.Text = message; else RepairDismStatusText.Text = message;
            _toastManager.Show(message, true);
        }
        finally
        {
            if (sfc)
            {
                _repairSfcRunning = false;
                RepairSfcButton.IsEnabled = true;
            }
            else
            {
                _repairDismRunning = false;
                RepairDismButton.IsEnabled = true;
            }
            SetBusy(false, "Reparo em segundo plano");
        }
    }

    private async void RefreshDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        await RefreshMetricsAsync();
        await UpdateSystemLabelsAsync();
        SetStatus("Diagnóstico atualizado");
    }
}
