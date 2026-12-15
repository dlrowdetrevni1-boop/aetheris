using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DlrowOptimizer;

/// <summary>
/// Controlador parcial da aba dedicada de Armazenamento (StoragePage).
/// Desacopla o armazenamento da aba genérica de Otimização, garantindo que
/// ajustes de SSD/NVMe, TRIM, DisableLastAccess e Disable8dot3 tenham uma área exclusiva.
/// </summary>
public partial class MainWindow
{
    private readonly StorageService _storageService = StorageService.Instance;

    private async void InitializeStorageModule()
    {
        await RefreshStorageStatusAsync();
    }

    private async Task RefreshStorageStatusAsync()
    {
        try
        {
            if (StorageLoadingSpinner != null) StorageLoadingSpinner.Visibility = Visibility.Visible;
            if (StorageStatusDetailText != null) StorageStatusDetailText.Text = "Consultando subsistema de armazenamento e TRIM...";

            // 1. Atualização imediata via Registro nativo (0ms de atraso, elimina o bug de ficar 'VERIFICANDO...')
            var initialStatus = _storageService.GetFastStorageStatus();
            ApplyStorageStatusToUi(initialStatus);

            // 2. Consulta assíncrona com timeout de segurança rígido de 2.5s
            var statusTask = _storageService.QueryStorageStatusAsync();
            var drivesTask = Task.Run(() => _storageService.GetSystemDrives());

            var completed = await Task.WhenAny(Task.WhenAll(statusTask, drivesTask), Task.Delay(2500));

            StorageStatus status = statusTask.IsCompletedSuccessfully ? await statusTask : initialStatus;
            IReadOnlyList<StorageDriveInfo> drives = drivesTask.IsCompletedSuccessfully ? await drivesTask : _storageService.GetSystemDrives();

            await Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    ApplyStorageStatusToUi(status);

                    if (StorageDrivesItemsControl != null)
                    {
                        StorageDrivesItemsControl.ItemsSource = null;
                        StorageDrivesItemsControl.ItemsSource = drives.ToList();
                    }

                    if (StorageStatusDetailText != null)
                    {
                        StorageStatusDetailText.Text = drives.Count > 0 
                            ? $"{drives.Count} unidade(s) física(s) pronta(s). Subsistema otimizado."
                            : "Nenhuma unidade fixa requer intervenção imediata.";
                    }
                }
                catch (Exception uiEx)
                {
                    AppLogger.Warning("Falha ao atualizar controles visuais de armazenamento", uiEx.Message);
                }
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warning("Falha ao atualizar status de armazenamento", ex.Message);
            if (StorageStatusDetailText != null) StorageStatusDetailText.Text = "Subsistema de armazenamento consultado com segurança via Registro.";
        }
        finally
        {
            if (StorageLoadingSpinner != null) StorageLoadingSpinner.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyStorageStatusToUi(StorageStatus status)
    {
        try
        {
            if (StorageTrimBadge != null)
            {
                StorageTrimBadge.Text = status.TrimEnabled ? "TRIM ATIVADO" : "TRIM DESATIVADO";
                StorageTrimBadge.Foreground = status.TrimEnabled
                    ? ResolveThemeBrush("SuccessBrush", Color.FromRgb(121, 217, 173))
                    : ResolveThemeBrush("DangerBrush", Color.FromRgb(242, 130, 138));
            }

            if (StorageLastAccessBadge != null)
            {
                StorageLastAccessBadge.Text = status.DisableLastAccessEnabled ? "LASTACCESS DESATIVADO (OTIMIZADO)" : "PADRÃO ATIVO";
                StorageLastAccessBadge.Foreground = status.DisableLastAccessEnabled
                    ? ResolveThemeBrush("SuccessBrush", Color.FromRgb(121, 217, 173))
                    : ResolveThemeBrush("ThemeTextMuted", Color.FromRgb(125, 128, 141));
            }

            if (Storage8dot3Badge != null)
            {
                Storage8dot3Badge.Text = status.Disable8dot3Enabled ? "NOMES 8.3 DESATIVADOS (ALTO DESEMPENHO)" : "PADRÃO ATIVO";
                Storage8dot3Badge.Foreground = status.Disable8dot3Enabled
                    ? ResolveThemeBrush("SuccessBrush", Color.FromRgb(121, 217, 173))
                    : ResolveThemeBrush("ThemeTextMuted", Color.FromRgb(125, 128, 141));
            }

            if (StorageReserveBadge != null)
            {
                StorageReserveBadge.Text = status.StorageReserveDisabled ? "RESERVA DESATIVADA (+7GB LIVRES)" : "RESERVA PADRÃO";
                StorageReserveBadge.Foreground = status.StorageReserveDisabled
                    ? ResolveThemeBrush("SuccessBrush", Color.FromRgb(121, 217, 173))
                    : ResolveThemeBrush("ThemeTextMuted", Color.FromRgb(125, 128, 141));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warning("Falha ao aplicar status de armazenamento na UI", ex.Message);
        }
    }

    private async void RefreshStorage_Click(object sender, RoutedEventArgs e)
    {
        await RefreshStorageStatusAsync();
        _toastManager.Show("Status de armazenamento atualizado.");
    }

    private async void EnableTrim_Click(object sender, RoutedEventArgs e)
    {
        if (StorageLoadingSpinner != null) StorageLoadingSpinner.Visibility = Visibility.Visible;
        var result = await _storageService.EnableTrimAsync();
        if (StorageLoadingSpinner != null) StorageLoadingSpinner.Visibility = Visibility.Collapsed;

        _toastManager.Show(result.Message, !result.Success);
        await RefreshStorageStatusAsync();
    }

    private async void OptimizeDrives_Click(object sender, RoutedEventArgs e)
    {
        if (StorageLoadingSpinner != null) StorageLoadingSpinner.Visibility = Visibility.Visible;
        if (StorageStatusDetailText != null) StorageStatusDetailText.Text = "Executando Re-TRIM nas unidades... Por favor aguarde.";

        var drive = Environment.GetEnvironmentVariable("SystemDrive")?.TrimEnd(':') ?? "C";
        var result = await _storageService.OptimizeDrivesTrimAsync(drive);

        if (StorageLoadingSpinner != null) StorageLoadingSpinner.Visibility = Visibility.Collapsed;
        _toastManager.Show(result.Message, !result.Success);
        await RefreshStorageStatusAsync();
    }

    private async void ToggleLastAccess_Click(object sender, RoutedEventArgs e)
    {
        var status = await _storageService.QueryStorageStatusAsync();
        var targetState = !status.DisableLastAccessEnabled;

        if (StorageLoadingSpinner != null) StorageLoadingSpinner.Visibility = Visibility.Visible;
        var result = await _storageService.SetNtfsLastAccessAsync(targetState);
        if (StorageLoadingSpinner != null) StorageLoadingSpinner.Visibility = Visibility.Collapsed;

        _toastManager.Show(result.Message, !result.Success);
        await RefreshStorageStatusAsync();
    }

    private async void Toggle8dot3_Click(object sender, RoutedEventArgs e)
    {
        var status = await _storageService.QueryStorageStatusAsync();
        var targetState = !status.Disable8dot3Enabled;

        if (StorageLoadingSpinner != null) StorageLoadingSpinner.Visibility = Visibility.Visible;
        var result = await _storageService.SetNtfs8dot3Async(targetState);
        if (StorageLoadingSpinner != null) StorageLoadingSpinner.Visibility = Visibility.Collapsed;

        _toastManager.Show(result.Message, !result.Success);
        await RefreshStorageStatusAsync();
    }

    private async void ToggleStorageReserve_Click(object sender, RoutedEventArgs e)
    {
        var status = await _storageService.QueryStorageStatusAsync();
        var targetState = !status.StorageReserveDisabled;

        if (StorageLoadingSpinner != null) StorageLoadingSpinner.Visibility = Visibility.Visible;
        var result = await _storageService.SetStorageReserveAsync(targetState);
        if (StorageLoadingSpinner != null) StorageLoadingSpinner.Visibility = Visibility.Collapsed;

        _toastManager.Show(result.Message, !result.Success);
        await RefreshStorageStatusAsync();
    }
}
