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
/// Busca global: índice de entradas, filtragem e animação de realce do destino encontrado.
/// Parte de <see cref="MainWindow"/> extraída do monólito original de 2.841 linhas.
/// </summary>
public partial class MainWindow
{
    private bool _searchPlaceholder = true;

    private readonly List<SearchEntry> _searchEntries = new();

    private void BuildSearchIndex()
    {
        _searchEntries.Clear();
        _searchEntries.AddRange(new[]
        {
            new SearchEntry("CPU em tempo real", "Home · atividade agregada de todos os núcleos", nameof(HomePage), nameof(CpuValue)),
            new SearchEntry("RAM", "Home · uso de memória", nameof(HomePage), nameof(RamValue)),
            new SearchEntry("Disco / SSD", "Home · atividade de E/S e ocupação", nameof(HomePage), nameof(DiskValue)),
            new SearchEntry("Processos ativos", "Home · contagem em tempo real", nameof(HomePage), nameof(ProcessValue)),
            new SearchEntry("Telemetry", "Optimization · DiagTrack e dmwappushservice", nameof(OptimizationPage), nameof(OptTelemetryToggle)),
            new SearchEntry("MMCSS Priority", "Optimization · SystemResponsiveness", nameof(OptimizationPage), nameof(OptMmcssToggle)),
            new SearchEntry("Network Throttling", "Optimization · Multimedia SystemProfile", nameof(OptimizationPage), nameof(OptNetworkToggle)),
            new SearchEntry("Power Throttling", "Optimization · PowerThrottlingOff", nameof(OptimizationPage), nameof(OptPowerThrottleToggle)),
            new SearchEntry("Hibernação", "Optimization · powercfg -h off", nameof(OptimizationPage), nameof(OptHibernationToggle)),
            new SearchEntry("SysMain / Superfetch", "Optimization · serviço de pré-carregamento", nameof(OptimizationPage), nameof(OptSysMainToggle)),
            new SearchEntry("Memory Compression", "Optimization · Disable-MMAgent", nameof(OptimizationPage), nameof(OptMemoryCompressionToggle)),
            new SearchEntry("Jogos", "Biblioteca · detecção e boost automático", nameof(GamesPage), nameof(GamesStatusBadge)),
            new SearchEntry("FiveM", "Jogos · prioridade automática", nameof(GamesPage), nameof(GameCardsItemsControl)),
            new SearchEntry("Valorant", "Jogos · prioridade automática", nameof(GamesPage), nameof(GameCardsItemsControl)),
            new SearchEntry("Counter-Strike 2", "Jogos · prioridade automática", nameof(GamesPage), nameof(GameCardsItemsControl)),
            new SearchEntry("GPU", "HAGS, Game Mode, capturas e plano de energia", nameof(GpuPage), nameof(GpuSelectionCard)),
            new SearchEntry("Otimização NVIDIA", "GPU · preset único seguro do Windows", nameof(GpuPage), nameof(GpuNvidiaPresetToggle)),
            new SearchEntry("Debloat", "Aplicativos, inicialização e serviços do Windows", nameof(WindowsAppsPage), nameof(DebloatAppsPanel)),
            new SearchEntry("Aplicativos instalados", "Debloat · desinstalador registrado", nameof(WindowsAppsPage), nameof(DebloatAppsPanel)),
            new SearchEntry("Inicialização", "Debloat · aplicativos que iniciam com o Windows", nameof(WindowsAppsPage), nameof(DebloatStartupPanel)),
            new SearchEntry("Serviços do Windows", "Debloat · ativar e desativar serviços", nameof(WindowsAppsPage), nameof(DebloatServicesPanel)),
            new SearchEntry("Xbox Game Bar", "Debloat · pacote padrão opcional", nameof(WindowsAppsPage), nameof(DebloatDefaultsPanel)),
            new SearchEntry("Mouse", "Mouse · aceleração e precisão", nameof(MousePage), nameof(DedicatedMouseToggle)),
            new SearchEntry("Teclado", "Teclado · repetição e acessibilidade", nameof(KeyboardPage), nameof(DedicatedKeyboardToggle)),
            new SearchEntry("Processador", "Processador · Core Parking", nameof(ProcessorPage), nameof(DedicatedProcessorToggle)),
            new SearchEntry("Spooler de Impressão", "Optimization · serviço opcional", nameof(OptimizationPage), nameof(OptSpoolerToggle)),
            new SearchEntry("Windows Search", "Optimization · indexação opcional", nameof(OptimizationPage), nameof(OptSearchToggle)),
            new SearchEntry("DNS", "Rede · flush e servidores DNS", nameof(NetworkPage), "NetworkDnsCard"),
            new SearchEntry("Nagle / TCP ACK", "Rede · TCPNoDelay e TcpAckFrequency", nameof(NetworkPage), "NetworkTcpCard"),
            new SearchEntry("Ping e perda de pacotes", "Rede · diagnóstico de estabilidade", nameof(NetworkPage), "NetworkPingCard"),
            new SearchEntry("Reparo SFC", "Reparo · arquivos do sistema", nameof(RepairPage), "RepairSfcButton"),
            new SearchEntry("Diagnóstico", "Diagnóstico · leituras do sistema", nameof(DiagnosticsPage), nameof(DiagOs)),
        });
    }

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox textBox || !_searchPlaceholder) return;
        textBox.Clear();
        _searchPlaceholder = false;
        textBox.Foreground = TryFindResource("TextPrimary") as Brush ?? new SolidColorBrush(Color.FromRgb(240, 240, 244));
    }

    private void SearchBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox textBox || !string.IsNullOrWhiteSpace(textBox.Text)) return;
        _searchPlaceholder = true;
        textBox.Text = "Pesquisar no painel...";
        textBox.Foreground = TryFindResource("TextSecondary") as Brush ?? new SolidColorBrush(Color.FromRgb(182, 182, 192));
        SearchPopup.IsOpen = false;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded || sender is not TextBox textBox || _searchPlaceholder) return;
        var query = textBox.Text.Trim();
        if (query.Length < 2)
        {
            SearchPopup.IsOpen = false;
            return;
        }
        var results = _searchEntries.Where(entry => entry.Title.Contains(query, StringComparison.OrdinalIgnoreCase) || entry.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(8).ToList();
        SearchResultsList.ItemsSource = results;
        SearchPopup.IsOpen = results.Count > 0;
        StatusText.Text = results.Count == 0 ? $"Pesquisa · nenhum resultado para {query}" : $"Pesquisa · {results.Count} resultado(s)";
    }

    private async void SearchResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SearchResultsList.SelectedItem is not SearchEntry entry) return;
        SearchPopup.IsOpen = false;
        SearchResultsList.SelectedItem = null;
        await SwitchPageAsync(entry.PageName);
        await HighlightSearchTargetAsync(entry.TargetName);
        SearchBox.Clear();
        _searchPlaceholder = true;
        SearchBox.Text = "Pesquisar no painel...";
        SearchBox.Foreground = TryFindResource("TextSecondary") as Brush ?? new SolidColorBrush(Color.FromRgb(182, 182, 192));
    }

    private async Task HighlightSearchTargetAsync(string targetName)
    {
        if (FindName(targetName) is Border border)
        {
            var originalBrush = border.BorderBrush;
            var originalThickness = border.BorderThickness;
            border.BorderBrush = TryFindResource("SuccessBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(43, 154, 103));
            border.BorderThickness = new Thickness(2);
            await Task.Delay(1200);
            border.BorderBrush = originalBrush;
            border.BorderThickness = originalThickness;
            return;
        }
        if (FindName(targetName) is Control control)
        {
            var originalOpacity = control.Opacity;
            control.Focus();
            control.Opacity = 0.55;
            await Task.Delay(300);
            control.Opacity = originalOpacity;
        }
    }

    private sealed record SearchEntry(string Title, string Subtitle, string PageName, string TargetName);
}
