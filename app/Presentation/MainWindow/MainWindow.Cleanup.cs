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
/// Sub-aba LIMPEZA: cálculo do espaço ocupado e remoção seletiva de cache, temporários,
/// logs do Visualizador de Eventos, Prefetch, Lixeira e cache do Windows Update.
/// Cada alvo tem seu próprio botão "Limpar" e contador de tamanho independente.
/// </summary>
public partial class MainWindow
{
    /// <summary>Controles por alvo de limpeza: rótulo de tamanho, botão e barra de estado.</summary>
    private readonly Dictionary<CleanupTarget, (TextBlock Size, Button Action, TextBlock State)> _cleanupControls = new();

    /// <summary>Alvos em execução, para impedir cliques duplicados enquanto o disco é varrido.</summary>
    private readonly HashSet<CleanupTarget> _cleanupRunning = new();

    private TextBlock? _cleanupTotalText;
    private bool _calculatingCleanupSizes;

    /// <summary>
    /// Monta a seção LIMPEZA com um cartão independente por alvo.
    /// A UI é construída uma única vez; os tamanhos são carregados de forma assíncrona.
    /// </summary>
    private Border BuildCleanupSection()
    {
        _cleanupControls.Clear();

        var section = new Border
        {
            Background = ThemeBrush("ThemeSurface", "#FFFFFF"),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 12),
            Tag = "Cleanup"
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "LIMPEZA",
            Foreground = ThemeBrush("ThemeTextStrong", "#252529"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 0, 0, 3)
        });
        stack.Children.Add(new TextBlock
        {
            Text = "Remoção seletiva de arquivos descartáveis. Nada é apagado sem o clique no botão correspondente; arquivos em uso pelo Windows são ignorados com segurança.",
            Foreground = ThemeBrush("ThemeTextMuted", "#99999E"),
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 0, 9)
        });

        foreach (var info in CleanupService.Targets)
        {
            stack.Children.Add(CreateCleanupRow(info));
        }

        var footer = new Border
        {
            Background = ThemeBrush("ThemeSurfaceAlt", "#F4F5F7"),
            BorderBrush = ThemeBrush("ThemeBorderSubtle", "#E4E4E9"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 3, 0, 0)
        };
        var footerGrid = new Grid();
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _cleanupTotalText = new TextBlock
        {
            Text = "Calculando espaço recuperável...",
            Foreground = ThemeBrush("ThemeTextStrong", "#252529"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_cleanupTotalText, 0);
        footerGrid.Children.Add(_cleanupTotalText);

        var recalculate = new Button
        {
            Content = "Recalcular",
            Style = TryFindResource("PrimaryButton") as Style,
            Padding = new Thickness(13, 6, 13, 6),
            VerticalAlignment = VerticalAlignment.Center
        };
        recalculate.Click += async (_, _) => await RefreshCleanupSizesAsync();
        Grid.SetColumn(recalculate, 1);
        footerGrid.Children.Add(recalculate);
        footer.Child = footerGrid;
        stack.Children.Add(footer);

        section.Child = stack;
        return section;
    }

    /// <summary>Cria o cartão de um alvo, com tamanho, estado e botão "Limpar" próprios.</summary>
    private Border CreateCleanupRow(CleanupTargetInfo info)
    {
        var isProtectedEventLogs = info.Target == CleanupTarget.EventLogs;
        var card = new Border
        {
            Background = ThemeBrush("ThemeSurface", "#FFFFFF"),
            BorderBrush = ThemeBrush("ThemeBorderSubtle", "#E4E4E9"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Tag = info.Target
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var texts = new StackPanel();
        texts.Children.Add(new TextBlock
        {
            Text = info.Title,
            Foreground = ThemeBrush("ThemeTextStrong", "#252529"),
            FontSize = 12
        });
        texts.Children.Add(new TextBlock
        {
            Text = info.Detail,
            Foreground = ThemeBrush("ThemeTextMuted", "#99999E"),
            FontSize = 9,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 520
        });
        var state = new TextBlock
        {
            Text = isProtectedEventLogs
                ? "Desativado por segurança; os registros de auditoria são preservados."
                : info.RequiresAdministrator ? "Requer execução como administrador." : string.Empty,
            Foreground = ThemeBrush("ThemeTextMuted", "#99999E"),
            FontSize = 9,
            Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        texts.Children.Add(state);
        Grid.SetColumn(texts, 0);
        grid.Children.Add(texts);

        var size = new TextBlock
        {
            Text = isProtectedEventLogs ? "Protegido" : "—",
            Foreground = ThemeBrush("ThemeTextStrong", "#252529"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            MinWidth = 84,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 12, 0)
        };
        Grid.SetColumn(size, 1);
        grid.Children.Add(size);

        var action = new Button
        {
            Content = isProtectedEventLogs ? "Protegido" : "Limpar",
            IsEnabled = !isProtectedEventLogs,
            Style = TryFindResource("PrimaryButton") as Style,
            Padding = new Thickness(15, 6, 15, 6),
            VerticalAlignment = VerticalAlignment.Center,
            Tag = info.Target,
            ToolTip = info.Detail
        };
        action.Click += CleanupTarget_Click;
        Grid.SetColumn(action, 2);
        grid.Children.Add(action);

        card.Child = grid;
        _cleanupControls[info.Target] = (size, action, state);
        return card;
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
            if (_cleanupTotalText is not null) _cleanupTotalText.Text = "Calculando espaço recuperável...";
            HomeRecoverableSpaceValue.Text = "...";
            HomeRecoverableSpaceDetail.Text = "Calculando alvos de limpeza...";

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

            if (_cleanupTotalText is not null)
            {
                _cleanupTotalText.Text = total <= 0
                    ? "Nada relevante para limpar neste momento."
                    : $"Espaço recuperável estimado: {CleanupService.FormatBytes(total)}";
                HomeRecoverableSpaceValue.Text = total <= 0 ? "0 B" : CleanupService.FormatBytes(total);
                HomeRecoverableSpaceDetail.Text = total <= 0 ? "Nenhum alvo relevante encontrado" : "Estimativa atualizada pela Limpeza";
            }
        }
        catch (Exception exception)
        {
            if (_cleanupTotalText is not null) _cleanupTotalText.Text = "Falha ao calcular tamanhos: " + exception.Message;
            HomeRecoverableSpaceValue.Text = "n/d";
            HomeRecoverableSpaceDetail.Text = "Não foi possível calcular agora";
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
            !CleanConfirmationDialog.Confirm(this, "Esvaziar a Lixeira?", "Esta ação remove permanentemente os itens da Lixeira em todas as unidades. O Dlrow não poderá restaurá-los depois. Deseja continuar?"))
            return;

        if (!_cleanupRunning.Add(target)) return;

        var info = CleanupService.Describe(target);
        _cleanupControls.TryGetValue(target, out var control);
        var originalContent = button.Content;

        try
        {
            button.IsEnabled = false;
            button.Content = "Limpando...";
            if (control.State is not null)
            {
                control.State.Text = "Removendo arquivos...";
                control.State.Foreground = ThemeBrush("ThemeTextMuted", "#99999E");
            }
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
            {
                control.State.Text = result.Message;
                control.State.Foreground = result.Success ? ThemeBrush("SuccessBrush", "#2B9A67") : ThemeBrush("DangerBrush", "#C25454");
            }

            _toastManager.Show(result.Message, !result.Success);
            SetStatus(result.Success ? $"{info.Title} · {result.FormattedBytes} liberados" : $"{info.Title} · falha na limpeza");
        }
        catch (Exception exception)
        {
            if (control.State is not null)
            {
                control.State.Text = "Falha: " + exception.Message;
                control.State.Foreground = ThemeBrush("DangerBrush", "#C25454");
            }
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
