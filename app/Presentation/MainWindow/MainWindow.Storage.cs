using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DlrowOptimizer;

/// <summary>
/// Armazenamento: unidades deste computador, TRIM e os ajustes do NTFS. Cada interruptor
/// grava na hora e o estado mostrado é sempre o que o Windows devolveu depois.
/// </summary>
public partial class MainWindow
{
    private readonly StorageService _storageService = StorageService.Instance;

    private StorageStatus? _storageStatus;

    private bool _synchronizingStorageUi;

    private bool _storageTrimRunning;

    private int _storageReadVersion;

    private readonly HashSet<string> _storageApplying = new(StringComparer.Ordinal);

    private StorageRow[]? _storageRows;

    /// <summary>Um ajuste do NTFS: como ler do estado do Windows e como gravar.</summary>
    private sealed record StorageRow(
        string Id,
        ToggleButton Toggle,
        TextBlock State,
        Func<StorageStatus, bool> IsApplied,
        Func<bool, Task<TweakResult>> ApplyAsync);

    private StorageRow[] StorageRows => _storageRows ??= new[]
    {
        new StorageRow("LastAccess", StorageLastAccessToggle, StorageLastAccessState,
            status => status.DisableLastAccessEnabled, enable => _storageService.SetNtfsLastAccessAsync(enable)),
        new StorageRow("ShortNames", StorageShortNamesToggle, StorageShortNamesState,
            status => status.Disable8dot3Enabled, enable => _storageService.SetNtfs8dot3Async(enable)),
        new StorageRow("Reserve", StorageReserveToggle, StorageReserveState,
            status => status.StorageReserveDisabled, enable => _storageService.SetStorageReserveAsync(enable))
    };

    /// <summary>
    /// Relê unidades e ajustes. Quando duas leituras se cruzam, vale a que começou por último.
    /// </summary>
    private async Task RefreshStorageStatusAsync()
    {
        var version = ++_storageReadVersion;
        StorageLoadingSpinner.Visibility = Visibility.Visible;
        try
        {
            // O Registro responde na hora; a consulta completa confirma em seguida.
            ApplyStorageStatusToUi(_storageService.GetFastStorageStatus());

            var statusTask = _storageService.QueryStorageStatusAsync();
            var drives = await Task.Run(() => _storageService.GetSystemDrives());
            if (version != _storageReadVersion) return;
            StorageDrivesItemsControl.ItemsSource = drives;
            StorageDrivesEmptyText.Visibility = drives.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            var status = await statusTask;
            if (version == _storageReadVersion) ApplyStorageStatusToUi(status);
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Falha ao ler o armazenamento", exception.Message);
            SetStatus($"O armazenamento não foi lido: {exception.Message}");
        }
        finally
        {
            if (version == _storageReadVersion) StorageLoadingSpinner.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyStorageStatusToUi(StorageStatus status)
    {
        _storageStatus = status;

        StorageTrimState.Text = StateWord(status.TrimEnabled);
        StorageTrimState.Foreground = status.TrimEnabled
            ? ThemeBrush("ThemeTextMuted", "#7D808D")
            : ThemeBrush("WarningBrush", "#E8C177");
        StorageTrimButton.Content = status.TrimEnabled ? "Executar agora" : "Ativar";
        StorageTrimButton.ToolTip = status.TrimEnabled
            ? "Pede ao Windows um TRIM completo da unidade do sistema. Pode levar um minuto."
            : "Liga o TRIM no Windows.";

        _synchronizingStorageUi = true;
        foreach (var row in StorageRows)
        {
            // Uma linha no meio de uma gravação fica como o usuário pediu até o resultado chegar.
            if (_storageApplying.Contains(row.Id)) continue;
            var applied = row.IsApplied(status);
            row.Toggle.IsChecked = applied;
            SetRowState(row.State, applied);
        }
        _synchronizingStorageUi = false;
    }

    private async void RefreshStorage_Click(object sender, RoutedEventArgs e)
    {
        await RefreshStorageStatusAsync();
        SetStatus("Armazenamento lido de novo");
    }

    private async void StorageTrim_Click(object sender, RoutedEventArgs e)
    {
        if (_storageTrimRunning) return;
        _storageTrimRunning = true;
        StorageTrimButton.IsEnabled = false;

        var enabled = _storageStatus?.TrimEnabled == true;
        var systemDrive = Environment.GetEnvironmentVariable("SystemDrive")?.TrimEnd(':') ?? "C";
        SetStatus(enabled ? "Executando o TRIM da unidade do sistema" : "Ativando o TRIM");
        try
        {
            var result = enabled
                ? await _storageService.OptimizeDrivesTrimAsync(systemDrive)
                : await _storageService.EnableTrimAsync();
            SetStatus(result.Message);
            _toastManager.Show(result.Message, !result.Success);
        }
        catch (Exception exception)
        {
            AppLogger.Error("Falha na ação de TRIM.", exception);
            SetStatus($"O TRIM não terminou: {exception.Message}");
            _toastManager.Show($"O TRIM não terminou: {exception.Message}", true);
        }
        finally
        {
            _storageTrimRunning = false;
            StorageTrimButton.IsEnabled = true;
        }

        await RefreshStorageStatusAsync();
    }

    private async void StorageToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingStorageUi || !IsLoaded || sender is not ToggleButton { Tag: string id } toggle) return;
        if (Array.Find(StorageRows, candidate => candidate.Id == id) is not { } row || !_storageApplying.Add(id)) return;

        var enable = toggle.IsChecked == true;
        var title = AutomationProperties.GetName(toggle);
        SetRowBusy(row.State, enable);
        try
        {
            var result = await row.ApplyAsync(enable);
            var message = result.Success
                ? enable ? $"{title}: aplicado e conferido no Windows." : $"{title}: o padrão do Windows voltou."
                : $"{title}: {result.Message}";
            SetStatus(message);
            _toastManager.Show(message, !result.Success);
        }
        catch (Exception exception)
        {
            AppLogger.Error($"Falha ao aplicar o ajuste de armazenamento {id}.", exception);
            SetStatus($"{title}: {exception.Message}");
            _toastManager.Show($"{title}: {exception.Message}", true);
        }
        finally
        {
            _storageApplying.Remove(id);
        }

        // Sucesso ou falha, a linha volta a mostrar o que o Windows informa.
        await RefreshStorageStatusAsync();
    }
}
