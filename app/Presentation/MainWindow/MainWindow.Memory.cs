using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DlrowOptimizer;

/// <summary>
/// Memória: uso real da RAM e os ajustes de cache e paginação. Cada interruptor grava
/// na hora. Quando o Windows recusa, o interruptor volta e o motivo fica escrito no
/// aviso da tela, nunca só num toast que some.
/// </summary>
public partial class MainWindow
{
    private bool _synchronizingMemoryUi;

    private readonly HashSet<string> _memoryApplying = new(StringComparer.OrdinalIgnoreCase);

    private Dictionary<string, (ToggleButton Toggle, TextBlock State)>? _memoryControls;

    /// <summary>Interruptor e estado de cada ajuste, resolvidos uma única vez.</summary>
    private IReadOnlyDictionary<string, (ToggleButton Toggle, TextBlock State)> MemoryControls => _memoryControls ??= new(StringComparer.OrdinalIgnoreCase)
    {
        ["MemoryCompression"] = (MemoryCompressionToggle, MemoryCompressionState),
        ["PagingExecutive"] = (PagingExecutiveToggle, PagingExecutiveState),
        ["LargeSystemCache"] = (LargeSystemCacheToggle, LargeSystemCacheState),
        ["FileSystemMemoryUsage"] = (FileSystemMemoryUsageToggle, FileSystemMemoryUsageState),
        ["ClearPageFile"] = (ClearPageFileToggle, ClearPageFileState)
    };

    private async Task RefreshMemoryStateAsync()
    {
        try
        {
            var state = await _memoryService.ReadStateAsync();

            if (state.TotalMb > 0)
            {
                MemoryUsagePercent.Text = $"{state.UsagePercent:N0}%";
                MemoryAvailableValue.Text = FormatGigabytes(state.AvailableMb);
                MemoryTotalValue.Text = FormatGigabytes(state.TotalMb);
            }
            else
            {
                MemoryUsagePercent.Text = "n/d";
                MemoryAvailableValue.Text = "n/d";
                MemoryTotalValue.Text = "n/d";
            }
            MemoryUsageBar.Value = Math.Clamp(state.UsagePercent, 0, 100);

            // Em cada linha, ligado quer dizer "ajuste aplicado". Por isso a compressão
            // entra invertida: o interruptor ligado é a compressão desativada.
            var applied = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                ["MemoryCompression"] = !state.MemoryCompressionEnabled,
                ["PagingExecutive"] = state.PagingExecutiveDisabled,
                ["LargeSystemCache"] = state.LargeSystemCacheOff,
                ["FileSystemMemoryUsage"] = state.FileSystemMemoryUsage >= 2,
                ["ClearPageFile"] = state.ClearPageFileAtShutdown
            };

            _synchronizingMemoryUi = true;
            foreach (var (id, control) in MemoryControls)
            {
                if (_memoryApplying.Contains(id)) continue;
                control.Toggle.IsChecked = applied[id];
                SetRowState(control.State, applied[id]);
            }
            _synchronizingMemoryUi = false;
        }
        catch (Exception exception)
        {
            _synchronizingMemoryUi = false;
            AppLogger.Warning("Falha ao ler o estado da memória", exception.Message);
            ShowMemoryNotice($"A memória não foi lida: {exception.Message}");
        }
    }

    private void ShowMemoryNotice(string? message)
    {
        MemoryStatusText.Text = message ?? string.Empty;
        MemoryNotice.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void MemoryToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingMemoryUi || !IsLoaded) return;
        if (sender is not ToggleButton { Tag: string id } toggle) return;
        if (!MemoryControls.TryGetValue(id, out var control) || !_memoryApplying.Add(id)) return;

        var enable = toggle.IsChecked == true;
        SetRowBusy(control.State, enable);
        ShowMemoryNotice(null);

        try
        {
            var result = await ApplyMemoryAsync(id, enable);
            if (!result.Success)
            {
                RevertMemoryToggle(control, enable);
                ShowMemoryNotice(string.IsNullOrWhiteSpace(result.Detail) ? result.Message : $"{result.Message} {result.Detail}");
                _toastManager.Show(result.Message, true);
                return;
            }

            SetStatus(result.Message);
            _toastManager.Show(result.Message);
        }
        catch (Exception exception)
        {
            AppLogger.Error($"Falha ao aplicar o ajuste de memória {id}.", exception);
            RevertMemoryToggle(control, enable);
            ShowMemoryNotice(exception.Message);
            _toastManager.Show(exception.Message, true);
            return;
        }
        finally
        {
            _memoryApplying.Remove(id);
        }

        await RefreshMemoryStateAsync();
    }

    private void RevertMemoryToggle((ToggleButton Toggle, TextBlock State) control, bool attempted)
    {
        _synchronizingMemoryUi = true;
        control.Toggle.IsChecked = !attempted;
        _synchronizingMemoryUi = false;
        SetRowState(control.State, !attempted);
    }

    private Task<MemoryActionResult> ApplyMemoryAsync(string id, bool enable) => id switch
    {
        // Ligar a linha é desativar a compressão; o serviço recebe o estado da compressão.
        "MemoryCompression" => _memoryService.SetMemoryCompressionAsync(!enable),
        "PagingExecutive" => _memoryService.SetPagingExecutiveAsync(enable),
        "LargeSystemCache" => _memoryService.SetLargeSystemCacheAsync(enable),
        "FileSystemMemoryUsage" => _memoryService.SetFileSystemMemoryUsageAsync(enable),
        "ClearPageFile" => _memoryService.SetClearPageFileAtShutdownAsync(enable),
        _ => Task.FromResult(MemoryActionResult.Fail($"Ajuste de memória não reconhecido: {id}."))
    };
}
