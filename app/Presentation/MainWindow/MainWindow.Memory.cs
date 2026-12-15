using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace DlrowOptimizer;

/// <summary>
/// Aba Memória RAM: leitura do uso real, tweaks de cache/paginação e liberação de
/// working sets. Substitui a antiga aba Placa de Vídeo.
///
/// Regra desta aba: nenhum toggle volta sozinho sem explicação. Quando o Windows
/// recusa a alteração, a mensagem exata do sistema vai para o toast e para a faixa
/// de status no rodapé da página.
/// </summary>
public partial class MainWindow
{
    private MemoryState? _memoryState;

    private bool _synchronizingMemoryUi;

    private readonly HashSet<string> _memoryApplying = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Toggle e legenda de cada ajuste, resolvidos uma única vez.</summary>
    private IReadOnlyDictionary<string, (ToggleButton Toggle, TextBlock Tag)> MemoryControls => _memoryControls ??= new Dictionary<string, (ToggleButton, TextBlock)>(StringComparer.OrdinalIgnoreCase)
    {
        ["MemoryCompression"] = (MemoryCompressionToggle, MemoryCompressionTag),
        ["PagingExecutive"] = (PagingExecutiveToggle, PagingExecutiveTag),
        ["LargeSystemCache"] = (LargeSystemCacheToggle, LargeSystemCacheTag),
        ["FileSystemMemoryUsage"] = (FileSystemMemoryUsageToggle, FileSystemMemoryUsageTag),
        ["ClearPageFile"] = (ClearPageFileToggle, ClearPageFileTag)
    };

    private Dictionary<string, (ToggleButton Toggle, TextBlock Tag)>? _memoryControls;

    private async Task RefreshMemoryStateAsync()
    {
        try
        {
            var state = await _memoryService.ReadStateAsync();
            _memoryState = state;

            MemoryUsageHeadline.Text = state.TotalMb > 0
                ? $"{state.TotalMb - state.AvailableMb:N0} MB em uso de {state.TotalMb:N0} MB"
                : "Não foi possível ler os contadores de memória.";
            MemoryUsageDetail.Text = state.TotalMb > 0
                ? $"{state.AvailableMb:N0} MB disponíveis · {state.CompressionDetail}"
                : state.CompressionDetail;
            MemoryUsagePercent.Text = $"{state.UsagePercent:N0}%";
            MemoryUsageBar.Value = Math.Clamp(state.UsagePercent, 0, 100);

            _synchronizingMemoryUi = true;
            // O toggle de compressão é invertido de propósito: ligado = compressão
            // desativada, que é o que o usuário está pedindo ao acioná-lo.
            MemoryCompressionToggle.IsChecked = !state.MemoryCompressionEnabled;
            PagingExecutiveToggle.IsChecked = state.PagingExecutiveDisabled;
            LargeSystemCacheToggle.IsChecked = state.LargeSystemCacheOff;
            FileSystemMemoryUsageToggle.IsChecked = state.FileSystemMemoryUsage >= 2;
            ClearPageFileToggle.IsChecked = state.ClearPageFileAtShutdown;
            _synchronizingMemoryUi = false;

            SetMemoryTag("MemoryCompression", !state.MemoryCompressionEnabled, state.CompressionDetail);
            SetMemoryTag("PagingExecutive", state.PagingExecutiveDisabled, state.PagingExecutiveDisabled ? "Kernel fixo na RAM." : "Padrão do Windows: kernel paginável.");
            SetMemoryTag("LargeSystemCache", state.LargeSystemCacheOff, state.LargeSystemCacheOff ? "Perfil de estação de trabalho." : "Perfil de servidor de arquivos.");
            SetMemoryTag("FileSystemMemoryUsage", state.FileSystemMemoryUsage >= 2, $"fsutil memoryusage = {state.FileSystemMemoryUsage}.");
            SetMemoryTag("ClearPageFile", state.ClearPageFileAtShutdown, state.ClearPageFileAtShutdown ? "Ativado: o desligamento fica mais lento." : "Desativado (recomendado).");
        }
        catch (Exception exception)
        {
            _synchronizingMemoryUi = false;
            MemoryStatusText.Text = $"Não foi possível consultar a memória: {exception.Message}";
        }
    }

    private void SetMemoryTag(string id, bool active, string detail)
    {
        if (!MemoryControls.TryGetValue(id, out var control)) return;
        control.Tag.Text = detail;
        control.Tag.Foreground = active
            ? ResolveThemeBrush("SuccessBrush", Color.FromRgb(43, 154, 103))
            : ResolveThemeBrush("ThemeTextMuted", Color.FromRgb(153, 153, 158));
    }

    private async void MemoryToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingMemoryUi || !IsLoaded) return;
        if (sender is not ToggleButton toggle || toggle.Tag is not string id) return;
        if (!MemoryControls.TryGetValue(id, out var control) || !_memoryApplying.Add(id)) return;

        var desejado = toggle.IsChecked == true;
        control.Tag.Text = "Aplicando no Windows...";

        try
        {
            var resultado = await AplicarMemoriaAsync(id, desejado);
            if (!resultado.Success)
            {
                // O toggle volta ao estado anterior, mas a razão fica visível: é
                // exatamente o comportamento silencioso que precisava acabar.
                _synchronizingMemoryUi = true;
                control.Toggle.IsChecked = !desejado;
                _synchronizingMemoryUi = false;
                control.Tag.Text = resultado.Message;
                control.Tag.Foreground = ResolveThemeBrush("DangerBrush", Color.FromRgb(198, 63, 63));
                MemoryStatusText.Text = string.IsNullOrWhiteSpace(resultado.Detail)
                    ? resultado.Message
                    : $"{resultado.Message}  ·  {resultado.Detail}";
                _toastManager.Show(resultado.Message, true);
                return;
            }

            MemoryStatusText.Text = string.IsNullOrWhiteSpace(resultado.Detail)
                ? resultado.Message
                : $"{resultado.Message}  ·  {resultado.Detail}";
            _toastManager.Show(resultado.Message);
            await RefreshMemoryStateAsync();
        }
        catch (Exception exception)
        {
            _synchronizingMemoryUi = true;
            control.Toggle.IsChecked = !desejado;
            _synchronizingMemoryUi = false;
            control.Tag.Text = exception.Message;
            MemoryStatusText.Text = $"{id}: {exception.Message}";
            _toastManager.Show($"{id}: {exception.Message}", true);
        }
        finally
        {
            _memoryApplying.Remove(id);
        }
    }

    private Task<MemoryActionResult> AplicarMemoriaAsync(string id, bool enabled) => id switch
    {
        // enabled = "desativar a compressão", por isso a inversão no serviço.
        "MemoryCompression" => _memoryService.SetMemoryCompressionAsync(!enabled),
        "PagingExecutive" => _memoryService.SetPagingExecutiveAsync(enabled),
        "LargeSystemCache" => _memoryService.SetLargeSystemCacheAsync(enabled),
        "FileSystemMemoryUsage" => _memoryService.SetFileSystemMemoryUsageAsync(enabled),
        "ClearPageFile" => _memoryService.SetClearPageFileAtShutdownAsync(enabled),
        _ => Task.FromResult(MemoryActionResult.Fail($"Ajuste de memória não reconhecido: {id}."))
    };

    private async void FlushMemory_Click(object sender, RoutedEventArgs e)
    {
        FlushMemoryButton.IsEnabled = false;
        SetBusy(true, "Liberando memória...");
        try
        {
            var resultado = await _memoryService.FlushWorkingSetsAsync();
            MemoryStatusText.Text = string.IsNullOrWhiteSpace(resultado.Detail)
                ? resultado.Message
                : $"{resultado.Message}  ·  {resultado.Detail}";
            _toastManager.Show(resultado.Message, !resultado.Success);
            await RefreshMemoryStateAsync();
        }
        catch (Exception exception)
        {
            MemoryStatusText.Text = $"Falha ao liberar memória: {exception.Message}";
            _toastManager.Show($"Falha ao liberar memória: {exception.Message}", true);
        }
        finally
        {
            FlushMemoryButton.IsEnabled = true;
            SetBusy(false, "Memória atualizada");
        }
    }
}
