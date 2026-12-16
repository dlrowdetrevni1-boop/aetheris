using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DlrowOptimizer;

/// <summary>
/// Memória: uso real da RAM e os ajustes de cache e paginação. Cada interruptor grava
/// na hora e só diz que deu certo depois de reler o Windows e achar o valor pedido.
/// Quando o Windows recusa, o interruptor volta e o motivo fica escrito no aviso da
/// tela, nunca só num toast que some.
/// </summary>
public partial class MainWindow
{
    private bool _synchronizingMemoryUi;

    /// <summary>Aviso mostrado porque a compressão não foi lida; sai quando uma leitura nova a traz.</summary>
    private string? _compressionNotice;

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
            ShowMemoryState(await _memoryService.ReadStateAsync());
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Falha ao ler o estado da memória", exception.Message);
            ShowMemoryNotice($"A memória não foi lida: {exception.Message}");
        }
    }

    /// <summary>
    /// Em cada linha, ligado quer dizer "ajuste aplicado". Por isso a compressão entra
    /// invertida: o interruptor ligado é a compressão desativada. Nulo é um valor que o
    /// Windows não informou.
    /// </summary>
    private static Dictionary<string, bool?> MemoryApplied(MemoryState state) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["MemoryCompression"] = !state.MemoryCompressionEnabled,
        ["PagingExecutive"] = state.PagingExecutiveDisabled,
        ["LargeSystemCache"] = state.LargeSystemCacheOff,
        ["FileSystemMemoryUsage"] = state.FileSystemMemoryUsage is { } usage ? usage >= 2 : (bool?)null,
        ["ClearPageFile"] = state.ClearPageFileAtShutdown
    };

    private void ShowMemoryState(MemoryState state)
    {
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

        var applied = MemoryApplied(state);
        _synchronizingMemoryUi = true;
        try
        {
            foreach (var (id, control) in MemoryControls)
            {
                if (_memoryApplying.Contains(id)) continue;
                if (applied[id] is not { } value)
                {
                    SetMemoryRowUnconfirmed(control.State);
                    continue;
                }
                control.Toggle.IsChecked = value;
                SetRowState(control.State, value);
            }
        }
        finally
        {
            _synchronizingMemoryUi = false;
        }

        // Sem a leitura da compressão a linha não afirma nada, e o aviso diz por quê.
        if (state.MemoryCompressionEnabled is null)
        {
            _compressionNotice = state.CompressionDetail;
            ShowMemoryNotice(_compressionNotice);
        }
        else if (_compressionNotice is not null)
        {
            // Uma leitura nova trouxe a compressão: o aviso dela sai, se ainda for ele na tela.
            if (MemoryStatusText.Text == _compressionNotice) ShowMemoryNotice(null);
            _compressionNotice = null;
        }
    }

    /// <summary>Sem leitura do Windows o interruptor fica onde está e a linha não afirma estado.</summary>
    private void SetMemoryRowUnconfirmed(TextBlock tag)
    {
        tag.Text = "Não confirmado";
        tag.Foreground = ThemeBrush("ThemeTextMuted", "#7D808D");
        AutomationProperties.SetName(tag, tag.Text);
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
        var title = AutomationProperties.GetName(toggle);
        SetRowBusy(control.State, enable);
        ShowMemoryNotice(null);

        var written = false;
        try
        {
            var result = await ApplyMemoryAsync(id, enable);
            if (!result.Success)
            {
                RevertMemoryToggle(control, enable);
                ShowMemoryNotice(string.IsNullOrWhiteSpace(result.Detail) ? result.Message : $"{result.Message} {result.Detail}");
                Notify(result.Message, true);
                return;
            }
            written = true;

            // O sucesso só é dito depois que o Windows devolve o valor pedido.
            var state = await _memoryService.ReadStateAsync();
            var applied = MemoryApplied(state)[id];
            _memoryApplying.Remove(id);
            ShowMemoryState(state);
            if (applied == enable)
            {
                Notify(result.Message);
                return;
            }

            var failure = applied is null
                ? $"{title}: o estado não pôde ser conferido no Windows."
                : $"{title}: o Windows não confirmou o estado pedido.";
            ShowMemoryNotice(id == "MemoryCompression" && state.MemoryCompressionEnabled is null
                ? $"{failure} {state.CompressionDetail}"
                : failure);
            Notify(failure, true);
        }
        catch (Exception exception)
        {
            AppLogger.Error($"Falha ao aplicar o ajuste de memória {id}.", exception);
            // Gravado e não relido, o estado é desconhecido: a linha não volta nem afirma nada.
            if (written) SetMemoryRowUnconfirmed(control.State);
            else RevertMemoryToggle(control, enable);
            ShowMemoryNotice(exception.Message);
            Notify(exception.Message, true);
        }
        finally
        {
            _memoryApplying.Remove(id);
        }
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
