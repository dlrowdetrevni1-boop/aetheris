using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DlrowOptimizer;

public partial class MainWindow
{
    private GpuManufacturer? _selectedGpuManufacturer;
    private GpuOptimizationState? _gpuOptimizationState;
    private bool _gpuOperationInProgress;
    private bool _synchronizingGpuUi;

    private void UpdateGpuDetectionUi(HardwareProfile profile)
    {
        if (GpuDetectedNameText is null) return;

        var detected = GpuOptimizationService.DetectManufacturer(profile);
        GpuDetectedNameText.Text = profile.GpuName;
        GpuDetectedManufacturerText.Text = detected is null
            ? "Fabricante: não confirmado pelo Windows"
            : $"Fabricante confirmado: {GpuOptimizationService.ManufacturerLabel(detected.Value)}";
        GpuDetectionStatusText.Text = detected is null ? "GPU não confirmada" : "GPU pronta";
        GpuRestoreButton.IsEnabled = _gpuOptimizationService.HasBackup && !_gpuOperationInProgress;
        UpdateGpuVendorGuidance(detected);
        UpdateGpuSelectionUi(detected);
    }

    private void UpdateGpuVendorGuidance(GpuManufacturer? manufacturer)
    {
        if (GpuVendorRecommendationText is null) return;

        GpuVendorRecommendationText.Text = manufacturer switch
        {
            GpuManufacturer.Nvidia =>
                "NVIDIA: mantenha o driver atualizado; use Reflex dentro dos jogos compatíveis e configure o modo de baixa latência por jogo no NVIDIA App ou Painel de Controle. O Aetheris aplica somente ajustes reversíveis do Windows.",
            GpuManufacturer.Amd =>
                "AMD: use Radeon Anti-Lag por jogo no AMD Software quando necessário e mantenha SAM/Re-Size BAR habilitado na BIOS se a plataforma oferecer suporte. O Aetheris não altera BIOS nem perfis Radeon.",
            GpuManufacturer.Intel =>
                "Intel: use XeSS e o modo de baixa latência por jogo quando disponíveis no Intel Graphics Software. ReBAR deve ser configurado na BIOS; o Aetheris não altera firmware.",
            _ =>
                "Selecione a GPU detectada para ver as recomendações compatíveis."
        };
    }

    private void UpdateGpuSelectionUi(GpuManufacturer? detected)
    {
        var buttons = new[]
        {
            (GpuNvidiaButton, GpuManufacturer.Nvidia),
            (GpuAmdButton, GpuManufacturer.Amd),
            (GpuIntelButton, GpuManufacturer.Intel)
        };

        foreach (var (button, manufacturer) in buttons)
        {
            var selected = _selectedGpuManufacturer == manufacturer;
            button.BorderBrush = selected
                ? ResolveThemeBrush("ThemeAccent", Color.FromRgb(52, 52, 62))
                : ResolveThemeBrush("ThemeBorderSubtle", Color.FromRgb(228, 228, 233));
            button.BorderThickness = new Thickness(selected ? 2 : 1);
            button.Opacity = _selectedGpuManufacturer is null || selected ? 1 : 0.72;
        }

        var isCorrect = _selectedGpuManufacturer is not null && detected == _selectedGpuManufacturer;
        GpuOptimizeButton.IsEnabled = isCorrect && !_gpuOperationInProgress;
        GpuSelectionIndicator.Background = isCorrect
            ? ResolveThemeBrush("ThemeAccent", Color.FromRgb(52, 52, 62))
            : ResolveThemeBrush("ThemeBorderSubtle", Color.FromRgb(228, 228, 233));
    }

    private async void RefreshGpuDetection_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuOperationInProgress) return;

        GpuDetectionSpinner.Visibility = Visibility.Visible;
        GpuDetectionStatusText.Text = "Detectando GPU...";
        try
        {
            _hardwareDetector.Invalidate();
            _hardwareProfile = await _hardwareDetector.DetectAsync();
            _hardwareTelemetryService.SetProfile(_hardwareProfile);
            UpdateGpuDetectionUi(_hardwareProfile);
            await RefreshGpuStateAsync();
            SetStatus("Detecção da GPU atualizada");
        }
        catch (Exception exception)
        {
            GpuDetectionStatusText.Text = "Falha na detecção";
            GpuDetectedNameText.Text = "GPU não identificada";
            GpuDetectedManufacturerText.Text = exception.Message;
            _toastManager.Show("Não foi possível consultar a placa de vídeo no Windows.", true);
        }
        finally
        {
            GpuDetectionSpinner.Visibility = Visibility.Collapsed;
        }
    }

    private void GpuManufacturer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || !TryParseManufacturer(button.Tag?.ToString(), out var manufacturer)) return;

        _selectedGpuManufacturer = manufacturer;
        var detected = _hardwareProfile is null ? null : GpuOptimizationService.DetectManufacturer(_hardwareProfile);
        var label = GpuOptimizationService.ManufacturerLabel(manufacturer);
        GpuSelectedManufacturerText.Text = label;

        if (detected is null)
        {
            GpuSelectionHintText.Text = "O Windows não confirmou uma GPU compatível. A aplicação está bloqueada até a detecção ser concluída.";
            GpuOptimizationStageText.Text = "Fabricante não confirmado";
            GpuOptimizationDetailText.Text = "Atualize a detecção e confirme o driver da placa de vídeo.";
            UpdateGpuVendorGuidance(null);
            _toastManager.Show("Fabricante não confirmado pelo Windows. Nenhuma alteração foi feita.", true);
        }
        else if (detected != manufacturer)
        {
            var detectedLabel = GpuOptimizationService.ManufacturerLabel(detected.Value);
            GpuSelectionHintText.Text = $"Esta seleção não corresponde à GPU detectada: {detectedLabel}. Escolha o fabricante correto.";
            GpuOptimizationStageText.Text = "Fabricante incorreto";
            GpuOptimizationDetailText.Text = $"Detectado: {detectedLabel} · selecionado: {label}. O botão de otimização permanece bloqueado.";
            UpdateGpuVendorGuidance(detected);
            _toastManager.Show($"Essa não é a fabricante da sua placa de vídeo. GPU detectada: {detectedLabel}.", true);
        }
        else
        {
            GpuSelectionHintText.Text = $"{label} confirmado pelo Windows. O aplicativo pode aplicar somente ajustes compatíveis e reversíveis.";
            GpuOptimizationStageText.Text = "Pronto para otimizar";
            GpuOptimizationDetailText.Text = "Clique em Otimizar GPU para iniciar a aplicação real.";
            UpdateGpuVendorGuidance(detected);
            _toastManager.Show($"{label} confirmado. Nenhuma alteração foi feita ainda.");
        }

        UpdateGpuSelectionUi(detected);
    }

    private async void OptimizeGpu_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuOperationInProgress || _selectedGpuManufacturer is null || _hardwareProfile is null) return;

        var profile = _hardwareProfile;
        var selectedManufacturer = _selectedGpuManufacturer.Value;
        var detected = GpuOptimizationService.DetectManufacturer(profile);
        if (detected != selectedManufacturer)
        {
            GpuManufacturer_Click(new Button { Tag = selectedManufacturer.ToString() }, e);
            return;
        }

        var plan = BuildGpuPlan();
        await RunGpuOperationAsync(
            "Otimizando GPU...",
            "Validando o fabricante e aplicando os ajustes compatíveis do Windows.",
            () => _gpuOptimizationService.OptimizeAsync(selectedManufacturer, profile, plan));
    }

    private async void RestoreGpuOptimization_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuOperationInProgress) return;

        await RunGpuOperationAsync(
            "Revertendo otimização...",
            "Restaurando os valores salvos antes da aplicação.",
            () => _gpuOptimizationService.RestoreAsync());
    }

    private async Task RunGpuOperationAsync(
        string runningText,
        string runningDetail,
        Func<Task<GpuOptimizationResult>> operation)
    {
        _gpuOperationInProgress = true;
        GpuDetectionStatusText.Text = "Operação em andamento";
        GpuOptimizationProgress.Visibility = Visibility.Visible;
        GpuOptimizationStageText.Text = runningText;
        GpuOptimizationDetailText.Text = runningDetail;
        GpuOptimizeButton.IsEnabled = false;
        GpuRestoreButton.IsEnabled = false;
        SetBusy(true, runningText);

        try
        {
            var result = await operation();
            await RefreshGpuStateAsync();
            GpuOptimizationStageText.Text = result.Message;
            GpuOptimizationDetailText.Text = result.Detail;
            GpuRestoreButton.IsEnabled = _gpuOptimizationService.HasBackup;
            SetStatus(result.Message);
            LastActionText.Text = result.Message;
            LastActionDetail.Text = result.Detail;
            _toastManager.Show(result.Detail.Length > 0 ? $"{result.Message}: {result.Detail}" : result.Message, !result.Success);
        }
        catch (OperationCanceledException)
        {
            GpuOptimizationStageText.Text = "Operação cancelada";
            GpuOptimizationDetailText.Text = "Nenhuma alteração adicional foi feita.";
            SetStatus("Otimização de GPU cancelada");
            _toastManager.Show("A otimização de GPU foi cancelada.", true);
        }
        catch (Exception exception)
        {
            GpuOptimizationStageText.Text = "Otimização não concluída";
            GpuOptimizationDetailText.Text = exception.Message;
            SetStatus("Falha na otimização de GPU");
            _toastManager.Show($"A otimização de GPU falhou: {exception.Message}", true);
        }
        finally
        {
            _gpuOperationInProgress = false;
            GpuOptimizationProgress.Visibility = Visibility.Collapsed;
            var detected = _hardwareProfile is null ? null : GpuOptimizationService.DetectManufacturer(_hardwareProfile);
            UpdateGpuSelectionUi(detected);
            GpuRestoreButton.IsEnabled = _gpuOptimizationService.HasBackup;
            SetBusy(false, "GPU atualizada");
        }
    }

    private async Task RefreshGpuStateAsync()
    {
        try
        {
            _synchronizingGpuUi = true;
            _gpuOptimizationState = await _gpuOptimizationService.ReadStateAsync();
            GpuNvidiaPresetToggle.IsChecked = true;
            _synchronizingGpuUi = false;
            GpuOptimizationDetailText.Text = _gpuOptimizationState.HagsAvailable
                ? $"Estado lido do Windows · plano atual: {_gpuOptimizationState.PowerSchemeDescription}."
                : $"Estado lido do Windows · HAGS indisponível neste driver · plano atual: {_gpuOptimizationState.PowerSchemeDescription}.";
            UpdateGpuSelectionUi(_hardwareProfile is null ? null : GpuOptimizationService.DetectManufacturer(_hardwareProfile));
        }
        catch (Exception exception)
        {
            _synchronizingGpuUi = false;
            GpuOptimizationDetailText.Text = $"Não foi possível ler todos os ajustes: {exception.Message}";
        }
    }

    private static GpuOptimizationPlan BuildGpuPlan() => new(
        Hags: true,
        GameMode: true,
        DisableGameDvr: true,
        FullscreenOptimizations: true,
        HighPerformancePowerPlan: true);

    private void GpuOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingGpuUi || _gpuOperationInProgress || !IsLoaded) return;
        GpuOptimizationStageText.Text = "Pronto para otimizar";
        GpuOptimizationDetailText.Text = "Todos os ajustes seguros estão selecionados e serão aplicados em lote após a confirmação do fabricante.";
        UpdateGpuSelectionUi(_hardwareProfile is null ? null : GpuOptimizationService.DetectManufacturer(_hardwareProfile));
    }

    private static bool TryParseManufacturer(string? value, out GpuManufacturer manufacturer)
    {
        manufacturer = value switch
        {
            "Nvidia" => GpuManufacturer.Nvidia,
            "Amd" => GpuManufacturer.Amd,
            "Intel" => GpuManufacturer.Intel,
            _ => default
        };
        return value is "Nvidia" or "Amd" or "Intel";
    }
}

