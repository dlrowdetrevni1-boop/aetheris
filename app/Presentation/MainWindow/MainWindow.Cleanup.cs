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
/// Aba Limpeza: cálculo do espaço ocupado e remoção seletiva de cache, temporários,
/// Prefetch, Lixeira e cache do Windows Update. Cada alvo tem o próprio botão "Limpar"
/// e o próprio tamanho; o total recuperável abre a aba.
/// </summary>
public partial class MainWindow
{
    /// <summary>Controles por alvo de limpeza: rótulo de tamanho, botão e barra de estado.</summary>
    private readonly Dictionary<CleanupTarget, (TextBlock Size, Button Action, TextBlock State)> _cleanupControls = new();

    /// <summary>Alvos em execução, para impedir cliques duplicados enquanto o disco é varrido.</summary>
    private readonly HashSet<CleanupTarget> _cleanupRunning = new();

    private TextBlock? _cleanupTotalValue;
    private TextBlock? _cleanupTotalText;
    private bool _calculatingCleanupSizes;

    /// <summary>
    /// Monta a aba Limpeza: o total recuperável em destaque e uma linha por alvo.
    /// A UI é construída uma única vez; os tamanhos são carregados de forma assíncrona.
    /// </summary>
    private StackPanel BuildCleanupSection()
    {
        _cleanupControls.Clear();
        var section = new StackPanel { Tag = "Cleanup" };

        var header = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        var total = new StackPanel();
        _cleanupTotalValue = new TextBlock { Text = "...", Style = (Style)FindResource("Readout"), Margin = new Thickness(-2, 0, 0, 0) };
        _cleanupTotalText = new TextBlock { Text = "Calculando o espaço que pode ser liberado", Style = (Style)FindResource("SectionLead"), Margin = new Thickness(0, 2, 0, 0) };
        total.Children.Add(_cleanupTotalValue);
        total.Children.Add(_cleanupTotalText);
        header.Children.Add(total);

        var recalculate = new Button { Content = "Recalcular", Style = (Style)FindResource("QuietButton"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        recalculate.Click += async (_, _) => await RefreshCleanupSizesAsync();
        header.Children.Add(recalculate);
        section.Children.Add(header);

        foreach (var info in CleanupService.Targets)
        {
            section.Children.Add(CreateCleanupRow(info));
        }
        return section;
    }

    /// <summary>Cria a linha de um alvo, com tamanho, resultado da última limpeza e botão "Limpar" próprios.</summary>
    private Border CreateCleanupRow(CleanupTargetInfo info)
    {
        var isProtected = info.Target == CleanupTarget.EventLogs;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var texts = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
        texts.Children.Add(new TextBlock { Text = info.Title, Style = (Style)FindResource("RowTitle") });
        texts.Children.Add(new TextBlock { Text = info.Detail, Style = (Style)FindResource("RowDetail") });
        // Só aparece depois de uma limpeza, com o que o Windows respondeu.
        var state = new TextBlock { Style = (Style)FindResource("RowDetail"), Visibility = Visibility.Collapsed };
        texts.Children.Add(state);
        grid.Children.Add(texts);

        var size = new TextBlock
        {
            Text = isProtected ? "Protegido" : "...",
            Style = (Style)FindResource(isProtected ? "RowState" : "FieldValue"),
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, isProtected ? 0 : 16, 0)
        };
        Grid.SetColumn(size, 1);
        grid.Children.Add(size);

        var action = new Button
        {
            Content = "Limpar",
            Style = (Style)FindResource("SecondaryButton"),
            Padding = new Thickness(14, 7, 14, 7),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = isProtected ? Visibility.Collapsed : Visibility.Visible,
            Tag = info.Target
        };
        AutomationProperties.SetName(action, $"Limpar {info.Title}");
        action.Click += CleanupTarget_Click;
        Grid.SetColumn(action, 2);
        grid.Children.Add(action);

        _cleanupControls[info.Target] = (size, action, state);
        return new Border { Style = (Style)FindResource("ListRow"), Child = grid, Tag = info.Target };
    }

    /// <summary>Total recuperável no topo da aba e no resumo da tela inicial, sempre com o mesmo valor.</summary>
    private void SetRecoverableSpace(string value, string detail)
    {
        if (_cleanupTotalValue is not null) _cleanupTotalValue.Text = value;
        if (_cleanupTotalText is not null) _cleanupTotalText.Text = detail;
        HomeRecoverableSpaceValue.Text = value;
        HomeRecoverableSpaceDetail.Text = detail;
    }

    private static void SetCleanupRowState(TextBlock state, string text, Brush foreground)
    {
        state.Text = text;
        state.Foreground = foreground;
        state.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Recalcula o tamanho de todos os alvos em paralelo, fora da thread de UI.
    /// </summary>
    private async Task RefreshCleanupSizesAsync()
    {
        if (_calculatingCleanupSizes || _cleanupControls.Count == 0) return;
        _calculatingCleanupSizes = true;
        try
        {
            foreach (var pair in _cleanupControls)
            {
                if (pair.Key == CleanupTarget.EventLogs || _cleanupRunning.Contains(pair.Key)) continue;
                pair.Value.Size.Text = "...";
            }
            SetRecoverableSpace("...", "Calculando o espaço que pode ser liberado");

            // Logs de eventos são exibidos como protegidos, nunca medidos como espaço recuperável.
            var targets = CleanupService.Targets
                .Where(info => info.Target != CleanupTarget.EventLogs)
                .Select(info => info.Target)
                .ToArray();
            var sizes = await Task.WhenAll(targets.Select(target => _cleanupService.CalculateTargetSizeAsync(target)));

            long total = 0;
            for (var index = 0; index < targets.Length; index++)
            {
                total += Math.Max(0, sizes[index]);
                if (!_cleanupControls.TryGetValue(targets[index], out var control)) continue;
                control.Size.Text = sizes[index] < 0 ? "n/d" : CleanupService.FormatBytes(sizes[index]);
            }

            SetRecoverableSpace(CleanupService.FormatBytes(total), total <= 0 ? "Nada a limpar agora" : "podem ser liberados neste PC");
        }
        catch (Exception exception)
        {
            SetRecoverableSpace("n/d", "O tamanho não pôde ser calculado: " + exception.Message);
        }
        finally
        {
            _calculatingCleanupSizes = false;
        }
    }

    /// <summary>Executa a limpeza de um único alvo, mantendo os demais botões utilizáveis.</summary>
    private async void CleanupTarget_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not CleanupTarget target) return;

        if (target == CleanupTarget.EventLogs)
        {
            const string protectedMessage = "Limpeza de logs desativada por segurança. Os registros de auditoria do Windows foram preservados.";
            SetStatus(protectedMessage);
            _toastManager.Show(protectedMessage, true);
            return;
        }

        if (target == CleanupTarget.RecycleBin &&
            !CleanConfirmationDialog.Confirm(this, "Esvaziar a Lixeira?", "Esta ação remove permanentemente os itens da Lixeira em todas as unidades. O Aetheris não poderá restaurá-los depois. Deseja continuar?"))
            return;

        if (!_cleanupRunning.Add(target)) return;

        var info = CleanupService.Describe(target);
        _cleanupControls.TryGetValue(target, out var control);
        var originalContent = button.Content;

        try
        {
            button.IsEnabled = false;
            button.Content = "Limpando...";
            if (control.State is not null) SetCleanupRowState(control.State, "Removendo arquivos", ThemeBrush("ThemeTextMuted", "#7D808D"));
            SetStatus($"Limpando {info.Title}...");

            var result = await _cleanupService.CleanAsync(
                target,
                destructiveActionConfirmed: target == CleanupTarget.RecycleBin);

            if (control.Size is not null)
            {
                var remaining = await _cleanupService.CalculateTargetSizeAsync(target);
                control.Size.Text = remaining < 0 ? "n/d" : CleanupService.FormatBytes(remaining);
            }
            if (control.State is not null)
                SetCleanupRowState(control.State, result.Message, result.Success ? ThemeBrush("SuccessBrush", "#79D9AD") : ThemeBrush("DangerBrush", "#F2828A"));

            _toastManager.Show(result.Message, !result.Success);
            SetStatus(result.Success ? $"{info.Title}: {result.FormattedBytes} liberados" : $"{info.Title}: a limpeza falhou");
        }
        catch (Exception exception)
        {
            if (control.State is not null) SetCleanupRowState(control.State, "Falha: " + exception.Message, ThemeBrush("DangerBrush", "#F2828A"));
            _toastManager.Show("Falha ao limpar " + info.Title + ": " + exception.Message, true);
        }
        finally
        {
            button.Content = originalContent;
            button.IsEnabled = true;
            _cleanupRunning.Remove(target);
        }
    }
}
