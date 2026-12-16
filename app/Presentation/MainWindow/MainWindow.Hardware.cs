using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DlrowOptimizer;

/// <summary>
/// Processador e Entrada (mouse e teclado), em que os interruptores só são gravados quando
/// o usuário aplica, e a visão geral de Componentes.
/// </summary>
public partial class MainWindow
{
    private HardwareProfile? _hardwareProfile;

    private HardwareOptimizationState? _hardwareState;

    private KernelHardwareState? _kernelHardwareState;

    private AdvancedHardwareState? _advancedHardwareState;

    private string? _hardwareReadError;

    private int _hardwareReadVersion;

    private PendingPage? _inputSwitches;

    private PendingPage? _processorSwitches;

    private PendingSwitches? _hardwareSwitches;

    private PendingPage InputSwitches => _inputSwitches ??= new("Mouse e teclado", new[]
    {
        HardwareRow(MouseAccelerationToggle, MouseAccelerationState, HardwareOptimizationItem.MouseAcceleration, () => _hardwareState?.MouseAccelerationOff == true),
        HardwareRow(MousePointerSpeedToggle, MousePointerSpeedState, HardwareOptimizationItem.MousePointerSpeed, () => _hardwareState?.MousePointerSpeedNeutral == true),
        HardwareRow(MouseIrqToggle, MouseIrqState, HardwareOptimizationItem.MouseIrqPriority, () => _kernelHardwareState?.IrqPriority == true),
        HardwareRow(MouseUsbSuspendToggle, MouseUsbSuspendState, HardwareOptimizationItem.UsbSelectiveSuspend, () => _kernelHardwareState?.UsbSelectiveSuspendDisabled == true),
        HardwareRow(KeyboardRepeatToggle, KeyboardRepeatState, HardwareOptimizationItem.KeyboardResponse, () => _hardwareState?.KeyboardResponseOptimized == true),
        HardwareRow(KeyboardAccessibilityToggle, KeyboardAccessibilityState, HardwareOptimizationItem.AccessibilityFilters, () => _hardwareState?.AccessibilityFiltersOff == true),
        HardwareRow(KeyboardBufferToggle, KeyboardBufferState, HardwareOptimizationItem.KeyboardBufferSize, () => _kernelHardwareState?.KeyboardBufferOptimized == true)
    }, InputSummaryText, InputSummaryDetail, ApplyInputButton);

    private PendingPage ProcessorSwitches => _processorSwitches ??= new("Processador", new[]
    {
        HardwareRow(ProcessorCoreParkingToggle, ProcessorCoreParkingState, HardwareOptimizationItem.CoreParking, () => _hardwareState?.CoreParkingDisabled == true),
        AdvancedRow(ProcessorUltimateToggle, ProcessorUltimateState, "UltimatePerformance", () => _advancedHardwareState?.UltimatePerformance == true),
        AdvancedRow(ProcessorPowerThrottleToggle, ProcessorPowerThrottleState, "PowerThrottling", () => _advancedHardwareState?.PowerThrottlingOff == true),
        AdvancedRow(ProcessorMmcssToggle, ProcessorMmcssState, "Mmcss", () => _advancedHardwareState?.Mmcss == true),
        AdvancedRow(ProcessorPriorityToggle, ProcessorPriorityState, "GamePriority", () => _advancedHardwareState?.GamePriority == true),
        AdvancedRow(ProcessorBackgroundToggle, ProcessorBackgroundState, "DisableBackgroundApps", () => _advancedHardwareState?.DisableBackgroundApps == true)
    }, ProcessorSummaryText, ProcessorSummaryDetail, ApplyProcessorButton);

    /// <summary>As duas telas dependem da mesma leitura, então dividem o mesmo controle de pendências.</summary>
    private PendingSwitches HardwareSwitches => _hardwareSwitches ??= new(
        this, ReadHardwareStateAsync, () => _hardwareState is not null, () => _hardwareReadError, InputSwitches, ProcessorSwitches);

    private PendingRow HardwareRow(ToggleButton toggle, TextBlock state, HardwareOptimizationItem item, Func<bool> isApplied) =>
        new(toggle, state, isApplied, async enable =>
        {
            var result = await _hardwareService.ApplyAsync(item, enable);
            return (result.Success, result.Message);
        });

    private PendingRow AdvancedRow(ToggleButton toggle, TextBlock state, string id, Func<bool> isApplied) =>
        new(toggle, state, isApplied, async enable =>
        {
            var result = await _advancedHardwareService.ApplyAsync(id, enable);
            return (result.Success, result.Message);
        });

    private async Task LoadHardwareProfileAsync()
    {
        try
        {
            _hardwareProfile = await _hardwareDetector.DetectAsync();
            _hardwareTelemetryService.SetProfile(_hardwareProfile);
            UpdateGpuDetectionUi(_hardwareProfile);
            await RefreshGpuStateAsync();
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Falha ao detectar o hardware", exception.Message);
            SetStatus($"O hardware não foi detectado: {exception.Message}");
        }
    }

    private Task RefreshHardwareStateAsync() => HardwareSwitches.RefreshAsync();

    /// <summary>
    /// Lê mouse, teclado, núcleos e ajustes de agendamento. Quando duas leituras se cruzam,
    /// vale a que começou por último; o resultado da anterior é descartado.
    /// </summary>
    private async Task ReadHardwareStateAsync()
    {
        var version = ++_hardwareReadVersion;
        try
        {
            var advancedRead = _advancedHardwareService.ReadAsync();
            var hardware = await _hardwareService.ReadAsync();
            var kernel = await _hardwareService.ReadKernelStateAsync();
            var advanced = await advancedRead;
            if (version != _hardwareReadVersion) return;
            _hardwareState = hardware;
            _kernelHardwareState = kernel;
            _advancedHardwareState = advanced;
            _hardwareReadError = null;
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Falha ao ler o estado de hardware", exception.Message);
            if (version == _hardwareReadVersion) _hardwareReadError = exception.Message;
        }
    }

    private void HardwareToggle_Changed(object sender, RoutedEventArgs e) => HardwareSwitches.ToggleChanged(sender);

    private async void ApplyInput_Click(object sender, RoutedEventArgs e) => await HardwareSwitches.ApplyAsync(InputSwitches);

    private async void ApplyProcessor_Click(object sender, RoutedEventArgs e) => await HardwareSwitches.ApplyAsync(ProcessorSwitches);

    /// <summary>Lê a visão geral de Componentes. Devolve falso quando a leitura falhou e o motivo já está na linha de estado.</summary>
    private async Task<bool> RefreshComponentsOverviewAsync()
    {
        try
        {
            var profile = _hardwareProfile ?? await _hardwareDetector.DetectAsync();
            _hardwareProfile = profile;

            ComponentsCpuNameText.Text = profile.CpuName;
            ComponentsCpuStatusText.Text = profile.CpuName.Contains("não identificado", StringComparison.OrdinalIgnoreCase)
                ? "Não confirmado"
                : "Detectado pelo Windows";

            ComponentsGpuNameText.Text = profile.GpuName;
            ComponentsGpuStatusText.Text = profile.GpuName.Contains("não identificada", StringComparison.OrdinalIgnoreCase)
                ? "Não confirmada"
                : "Detectada pelo Windows";

            var memory = await _memoryService.ReadStateAsync();
            if (memory.TotalMb > 0)
            {
                ComponentsMemoryText.Text = FormatGigabytes(memory.TotalMb);
                ComponentsMemoryStatusText.Text = $"{memory.UsagePercent:N0}% em uso";
            }
            else
            {
                ComponentsMemoryText.Text = "Não disponível";
                ComponentsMemoryStatusText.Text = "Não confirmada";
            }

            // Fora da thread da interface, e o tipo antes de IsReady: perguntar a uma unidade de
            // rede fora do ar ou a um leitor de disco vazio se está pronto pode demorar segundos.
            var systemDrive = await Task.Run(() =>
            {
                var drives = DriveInfo.GetDrives()
                    .Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady && drive.TotalSize > 0)
                    .OrderByDescending(drive => drive.TotalSize)
                    .ToArray();
                var system = drives.FirstOrDefault(drive =>
                    string.Equals(drive.Name, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase))
                    ?? drives.FirstOrDefault();
                return system is null ? ((string Name, double FreePercent)?)null : (system.Name, system.AvailableFreeSpace * 100d / system.TotalSize);
            });

            if (systemDrive is { } found)
            {
                ComponentsStorageText.Text = $"{found.Name.TrimEnd('\\')} com {found.FreePercent:N0}% livre";
                ComponentsStorageStatusText.Text = found.FreePercent < 10 ? "Pouco espaço livre" : "Espaço disponível";
            }
            else
            {
                ComponentsStorageText.Text = "Nenhum volume";
                ComponentsStorageStatusText.Text = "Não confirmado";
            }
            return true;
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Falha ao ler a visão geral dos componentes", exception.Message);
            // Um nome que a leitura não alcançou não fica dizendo "Lendo" para sempre.
            foreach (var name in new[] { ComponentsCpuNameText, ComponentsGpuNameText, ComponentsMemoryText, ComponentsStorageText })
                if (name.Text == "Lendo") name.Text = "Não disponível";
            ComponentsCpuStatusText.Text = "Leitura indisponível";
            ComponentsGpuStatusText.Text = "Leitura indisponível";
            ComponentsMemoryStatusText.Text = "Leitura indisponível";
            ComponentsStorageStatusText.Text = "Leitura indisponível";
            SetStatus($"Os componentes não foram lidos: {exception.Message}");
            return false;
        }
    }

    private async void RefreshComponents_Click(object sender, RoutedEventArgs e)
    {
        SetStatus("Lendo os componentes");
        try
        {
            _hardwareDetector.Invalidate();
            _hardwareProfile = await _hardwareDetector.DetectAsync();
            _hardwareTelemetryService.SetProfile(_hardwareProfile);
            UpdateGpuDetectionUi(_hardwareProfile);
            await RefreshHardwareStateAsync();
            // A frase neutra só vale quando as duas leituras deram certo; senão fica o motivo da falha.
            if (!await RefreshComponentsOverviewAsync()) return;
            if (_hardwareReadError is { } error)
            {
                SetStatus($"Os componentes não foram lidos: {error}");
                return;
            }
            SetStatus("Componentes lidos de novo. Nada foi alterado.");
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Falha ao reler os componentes", exception.Message);
            SetStatus($"Os componentes não foram lidos: {exception.Message}");
        }
    }

    /// <summary>Memória em megabytes escrita em GB com uma casa, no formato do português.</summary>
    private static string FormatGigabytes(double megabytes) =>
        DisplayCulture.Format($"{megabytes / 1024d:0.#} GB");
}
