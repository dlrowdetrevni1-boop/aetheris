using System.Windows;
using System.Windows.Controls;

namespace DlrowOptimizer;

/// <summary>
/// Placa de vídeo: mostra a GPU informada pelo Windows, o estado dos cinco ajustes
/// que o Aetheris aplica em conjunto e permite aplicar ou desfazer esse conjunto.
/// </summary>
public partial class MainWindow
{
    /// <summary>GUID do plano "Alto desempenho" do Windows, o alvo de SCHEME_MIN.</summary>
    private const string HighPerformanceSchemeGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    private static readonly GpuOptimizationPlan GpuPlan = new(
        Hags: true,
        GameMode: true,
        DisableGameDvr: true,
        FullscreenOptimizations: true,
        HighPerformancePowerPlan: true);

    private GpuOptimizationState? _gpuOptimizationState;

    private bool _gpuOperationInProgress;

    private GpuManufacturer? DetectedGpuManufacturer =>
        _hardwareProfile is null ? null : GpuOptimizationService.DetectManufacturer(_hardwareProfile);

    private void UpdateGpuDetectionUi(HardwareProfile profile)
    {
        var detected = GpuOptimizationService.DetectManufacturer(profile);
        GpuDetectedNameText.Text = profile.GpuName;
        GpuDetectedManufacturerText.Text = detected is null
            ? "O Windows não informou uma GPU NVIDIA, AMD ou Intel. Instale o driver da placa e detecte de novo."
            : $"{GpuOptimizationService.ManufacturerLabel(detected.Value)}, confirmada pelo Windows.";

        GpuVendorRecommendationText.Text = detected switch
        {
            GpuManufacturer.Nvidia =>
                "Mantenha o driver atualizado, ligue o Reflex dentro dos jogos que têm suporte e ajuste o modo de baixa latência por jogo no aplicativo da NVIDIA. O Aetheris não mexe no perfil do driver.",
            GpuManufacturer.Amd =>
                "Use o Radeon Anti-Lag por jogo no AMD Software e deixe o Resizable BAR ligado na BIOS, se a placa-mãe oferecer. O Aetheris não mexe na BIOS nem nos perfis Radeon.",
            GpuManufacturer.Intel =>
                "Use o XeSS e o modo de baixa latência por jogo no Intel Graphics Software quando existirem. O Resizable BAR é ligado na BIOS; o Aetheris não mexe no firmware.",
            _ => string.Empty
        };
        GpuVendorSection.Visibility = detected is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateGpuSummary();
    }

    private async void RefreshGpuDetection_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuOperationInProgress) return;

        GpuDetectionSpinner.Visibility = Visibility.Visible;
        try
        {
            _hardwareDetector.Invalidate();
            _hardwareProfile = await _hardwareDetector.DetectAsync();
            _hardwareTelemetryService.SetProfile(_hardwareProfile);
            UpdateGpuDetectionUi(_hardwareProfile);
            await RefreshGpuStateAsync();
            SetStatus("Placa de vídeo detectada de novo");
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Falha ao detectar a placa de vídeo", exception.Message);
            GpuDetectedNameText.Text = "Placa de vídeo não identificada";
            GpuDetectedManufacturerText.Text = exception.Message;
            _toastManager.Show("O Windows não respondeu à consulta da placa de vídeo.", true);
        }
        finally
        {
            GpuDetectionSpinner.Visibility = Visibility.Collapsed;
        }
    }

    private async void OptimizeGpu_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuOperationInProgress || _hardwareProfile is not { } profile || DetectedGpuManufacturer is not { } manufacturer) return;

        await RunGpuOperationAsync(
            "Aplicando os ajustes da placa de vídeo",
            () => _gpuOptimizationService.OptimizeAsync(manufacturer, profile, GpuPlan));
    }

    private async void RestoreGpuOptimization_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuOperationInProgress) return;

        await RunGpuOperationAsync(
            "Restaurando os valores de antes",
            () => _gpuOptimizationService.RestoreAsync());
    }

    private async Task RunGpuOperationAsync(string activity, Func<Task<GpuOptimizationResult>> operation)
    {
        _gpuOperationInProgress = true;
        GpuOptimizationProgress.Visibility = Visibility.Visible;
        GpuOptimizeButton.IsEnabled = false;
        GpuRestoreButton.IsEnabled = false;
        SetGpuSummary(activity, "O estado é relido do Windows ao terminar.");
        SetStatus(activity);

        string? headline = null;
        var detail = string.Empty;
        try
        {
            var result = await operation();
            headline = result.Message;
            detail = result.Detail;
            SetStatus(result.Message);
            _toastManager.Show(result.Message, !result.Success);
        }
        catch (OperationCanceledException)
        {
            headline = "Operação cancelada";
            detail = "Nada mais foi alterado.";
            SetStatus(headline);
        }
        catch (Exception exception)
        {
            AppLogger.Error("Falha na operação da placa de vídeo.", exception);
            headline = "A operação não terminou";
            detail = exception.Message;
            SetStatus(headline);
            _toastManager.Show($"A operação da placa de vídeo falhou: {exception.Message}", true);
        }
        finally
        {
            _gpuOperationInProgress = false;
            GpuOptimizationProgress.Visibility = Visibility.Collapsed;
        }

        await RefreshGpuStateAsync();
        // O resultado da operação fica na barra até a próxima leitura ou ação.
        if (headline is not null) SetGpuSummary(headline, detail);
    }

    private async Task RefreshGpuStateAsync()
    {
        try
        {
            _gpuOptimizationState = await _gpuOptimizationService.ReadStateAsync();
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Falha ao ler os ajustes da placa de vídeo", exception.Message);
            _gpuOptimizationState = null;
            SetGpuSummary("O estado do Windows não foi lido", exception.Message);
            GpuOptimizeButton.IsEnabled = false;
            GpuRestoreButton.IsEnabled = _gpuOptimizationService.HasBackup && !_gpuOperationInProgress;
            return;
        }

        UpdateGpuSummary();
    }

    /// <summary>Estado de cada ajuste, resumo da barra de ação e botões disponíveis.</summary>
    private void UpdateGpuSummary()
    {
        GpuOptimizeButton.IsEnabled = false;
        GpuRestoreButton.IsEnabled = _gpuOptimizationService.HasBackup && !_gpuOperationInProgress;
        if (_gpuOperationInProgress || _gpuOptimizationState is not { } state) return;

        var highPerformance = string.Equals(state.ActivePowerScheme, HighPerformanceSchemeGuid, StringComparison.OrdinalIgnoreCase);
        (TextBlock Tag, bool Applied, bool Available)[] rows =
        {
            (GpuHagsState, state.HagsEnabled, state.HagsAvailable),
            (GpuGameModeState, state.GameModeEnabled, true),
            (GpuCaptureState, !state.GameDvrEnabled, true),
            (GpuFullscreenState, state.FullscreenOptimizationsEnabled, true),
            (GpuPowerPlanState, highPerformance, true)
        };
        foreach (var (tag, applied, available) in rows)
        {
            tag.Text = !available ? "Indisponível" : applied ? "Aplicado" : "Não aplicado";
            tag.Foreground = ThemeBrush(applied && available ? "ThemeTextMid" : "ThemeTextMuted", "#7D808D");
        }

        var total = rows.Count(row => row.Available);
        var done = rows.Count(row => row.Available && row.Applied);
        if (DetectedGpuManufacturer is null)
        {
            SetGpuSummary("Fabricante não reconhecido", "Os ajustes só são aplicados com uma GPU NVIDIA, AMD ou Intel confirmada.");
            return;
        }

        // Com tudo aplicado não sobra o que gravar: o botão principal só acende se houver trabalho.
        GpuOptimizeButton.IsEnabled = done < total;
        SetGpuSummary(
            done == total ? "Os ajustes já estão aplicados" : $"{done} de {total} ajustes aplicados",
            $"Plano de energia em uso: {state.PowerSchemeDescription}.");
    }

    private void SetGpuSummary(string headline, string detail)
    {
        GpuSummaryText.Text = headline;
        GpuSummaryDetail.Text = detail;
        GpuSummaryDetail.ToolTip = detail.Length > 90 ? detail : null;
    }
}
