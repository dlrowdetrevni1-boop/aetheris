using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DlrowOptimizer;

/// <summary>
/// Telas de hardware em que os interruptores só são gravados quando o usuário aplica:
/// Processador e Entrada (mouse e teclado). Inclui a visão geral de Componentes.
/// </summary>
public partial class MainWindow
{
    private HardwareProfile? _hardwareProfile;

    private HardwareOptimizationState? _hardwareState;

    private KernelHardwareState? _kernelHardwareState;

    private AdvancedHardwareState? _advancedHardwareState;

    private string? _hardwareReadError;

    private int _hardwareReadVersion;

    private bool _synchronizingHardwareUi;

    private bool _hardwareApplying;

    /// <summary>Interruptores que o usuário mexeu e ainda não aplicou.</summary>
    private readonly HashSet<ToggleButton> _editedHardwareToggles = new();

    private PendingRow[]? _inputRows;

    private PendingRow[]? _processorRows;

    /// <summary>
    /// Um interruptor que espera o botão de aplicar. <see cref="IsApplied"/> responde com o
    /// estado lido do Windows; <see cref="ApplyAsync"/> grava e devolve a mensagem do serviço.
    /// </summary>
    private sealed record PendingRow(
        ToggleButton Toggle,
        TextBlock State,
        Func<bool> IsApplied,
        Func<bool, Task<(bool Success, string Message)>> ApplyAsync)
    {
        public string Title => AutomationProperties.GetName(Toggle);

        public bool Requested => Toggle.IsChecked == true;

        public bool IsPending => Requested != IsApplied();
    }

    private PendingRow[] InputRows => _inputRows ??= new[]
    {
        HardwareRow(MouseAccelerationToggle, MouseAccelerationState, HardwareOptimizationItem.MouseAcceleration, () => _hardwareState?.MouseAccelerationOff == true),
        HardwareRow(MousePointerSpeedToggle, MousePointerSpeedState, HardwareOptimizationItem.MousePointerSpeed, () => _hardwareState?.MousePointerSpeedNeutral == true),
        HardwareRow(MouseIrqToggle, MouseIrqState, HardwareOptimizationItem.MouseIrqPriority, () => _kernelHardwareState?.IrqPriority == true),
        HardwareRow(MouseUsbSuspendToggle, MouseUsbSuspendState, HardwareOptimizationItem.UsbSelectiveSuspend, () => _kernelHardwareState?.UsbSelectiveSuspendDisabled == true),
        HardwareRow(KeyboardRepeatToggle, KeyboardRepeatState, HardwareOptimizationItem.KeyboardResponse, () => _hardwareState?.KeyboardResponseOptimized == true),
        HardwareRow(KeyboardAccessibilityToggle, KeyboardAccessibilityState, HardwareOptimizationItem.AccessibilityFilters, () => _hardwareState?.AccessibilityFiltersOff == true),
        HardwareRow(KeyboardBufferToggle, KeyboardBufferState, HardwareOptimizationItem.KeyboardBufferSize, () => _kernelHardwareState?.KeyboardBufferOptimized == true)
    };

    private PendingRow[] ProcessorRows => _processorRows ??= new[]
    {
        HardwareRow(ProcessorCoreParkingToggle, ProcessorCoreParkingState, HardwareOptimizationItem.CoreParking, () => _hardwareState?.CoreParkingDisabled == true),
        AdvancedRow(ProcessorUltimateToggle, ProcessorUltimateState, "UltimatePerformance", () => _advancedHardwareState?.UltimatePerformance == true),
        AdvancedRow(ProcessorPowerThrottleToggle, ProcessorPowerThrottleState, "PowerThrottling", () => _advancedHardwareState?.PowerThrottlingOff == true),
        AdvancedRow(ProcessorMmcssToggle, ProcessorMmcssState, "Mmcss", () => _advancedHardwareState?.Mmcss == true),
        AdvancedRow(ProcessorPriorityToggle, ProcessorPriorityState, "GamePriority", () => _advancedHardwareState?.GamePriority == true),
        AdvancedRow(ProcessorBackgroundToggle, ProcessorBackgroundState, "DisableBackgroundApps", () => _advancedHardwareState?.DisableBackgroundApps == true)
    };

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

    /// <summary>
    /// Relê o Windows e alinha os interruptores das duas telas; o que o usuário mexeu e ainda
    /// não aplicou continua como ele deixou. Durante uma aplicação a chamada é ignorada: quem
    /// aplica faz as próprias leituras e alinha tudo ao terminar.
    /// </summary>
    private async Task RefreshHardwareStateAsync()
    {
        if (_hardwareApplying) return;
        await ReadHardwareStateAsync();
        if (_hardwareApplying) return;
        SyncHardwareRows();
    }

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

    private void SyncHardwareRows()
    {
        if (_hardwareReadError is null && _hardwareState is not null)
        {
            _synchronizingHardwareUi = true;
            foreach (var row in InputRows.Concat(ProcessorRows))
            {
                // Uma escolha ainda não aplicada continua de pé; o resto espelha o Windows.
                if (_editedHardwareToggles.Contains(row.Toggle) && row.IsPending) continue;
                _editedHardwareToggles.Remove(row.Toggle);
                row.Toggle.IsChecked = row.IsApplied();
            }
            _synchronizingHardwareUi = false;
        }
        UpdateHardwareSummaries();
    }

    private void UpdateHardwareSummaries()
    {
        UpdatePendingSummary(InputRows, InputSummaryText, InputSummaryDetail, ApplyInputButton);
        UpdatePendingSummary(ProcessorRows, ProcessorSummaryText, ProcessorSummaryDetail, ApplyProcessorButton);
    }

    /// <summary>Estado de cada linha e o resumo da barra de ação de uma tela.</summary>
    private void UpdatePendingSummary(PendingRow[] rows, TextBlock headline, TextBlock detail, Button apply)
    {
        if (_hardwareReadError is not null || _hardwareState is null)
        {
            apply.IsEnabled = false;
            if (_hardwareReadError is null) return;
            headline.Text = "O estado do Windows não foi lido";
            detail.Text = _hardwareReadError;
            return;
        }

        var active = 0;
        var pending = 0;
        foreach (var row in rows)
        {
            var applied = row.IsApplied();
            if (applied) active++;
            if (row.IsPending) pending++;
            SetRowState(row.State, applied, row.IsPending);
        }

        apply.IsEnabled = pending > 0 && !_hardwareApplying;
        if (_hardwareApplying) return;

        headline.Text = pending switch
        {
            0 => $"{active} de {rows.Length} ajustes ativos",
            1 => "1 alteração pendente",
            _ => $"{pending} alterações pendentes"
        };
        detail.Text = pending == 0
            ? "Os interruptores mostram o que vale no Windows agora."
            : "Nada foi gravado ainda.";
    }

    private void HardwareToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingHardwareUi || !IsLoaded) return;
        if (sender is ToggleButton toggle) _editedHardwareToggles.Add(toggle);
        UpdateHardwareSummaries();
    }

    private async void ApplyInput_Click(object sender, RoutedEventArgs e) =>
        await ApplyPendingRowsAsync("Mouse e teclado", InputRows);

    private async void ApplyProcessor_Click(object sender, RoutedEventArgs e) =>
        await ApplyPendingRowsAsync("Processador", ProcessorRows);

    private async Task ApplyPendingRowsAsync(string title, PendingRow[] rows)
    {
        if (_hardwareApplying) return;
        var changes = rows.Where(row => row.IsPending).Select(row => (Row: row, Enable: row.Requested)).ToList();
        if (changes.Count == 0) return;

        _hardwareApplying = true;
        ApplyInputButton.IsEnabled = false;
        ApplyProcessorButton.IsEnabled = false;
        BeginOperationProgress(title, "Gravando e conferindo cada ajuste");
        var failures = new List<string>();
        var confirmed = 0;
        try
        {
            for (var index = 0; index < changes.Count; index++)
            {
                var (row, enable) = changes[index];
                SetRowBusy(row.State, enable);
                UpdateOperationProgress(index * 100d / changes.Count, row.Title);
                var outcome = await ApplyAndVerifyAsync(row, enable);
                if (outcome.Success) confirmed++;
                else failures.Add($"{row.Title}: {outcome.Message}");
            }
        }
        catch (Exception exception)
        {
            AppLogger.Error($"Falha ao aplicar ajustes de {title}.", exception);
            failures.Add(exception.Message);
        }
        finally
        {
            _hardwareApplying = false;
        }

        // O que acabou de ser tentado volta a espelhar o Windows, tenha dado certo ou não.
        foreach (var (row, _) in changes) _editedHardwareToggles.Remove(row.Toggle);
        await ReadHardwareStateAsync();
        SyncHardwareRows();

        var summary = failures.Count == 0
            ? confirmed == 1 ? "1 ajuste aplicado e confirmado pelo Windows" : $"{confirmed} ajustes aplicados e confirmados pelo Windows"
            : $"{confirmed} de {changes.Count} ajustes confirmados pelo Windows";
        await CompleteOperationProgressAsync(title, summary, failures.Count == 0);
        SetStatus(summary);
        _toastManager.Show(failures.Count == 0 ? $"{summary}." : $"{summary}. {string.Join(" ", failures)}", failures.Count > 0);
    }

    /// <summary>
    /// Grava, relê e confere. O Windows às vezes só aceita na segunda gravação, por isso
    /// há uma nova tentativa antes de a linha ser dada como não confirmada.
    /// </summary>
    private async Task<(bool Success, string Message)> ApplyAndVerifyAsync(PendingRow row, bool enable)
    {
        var message = string.Empty;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0) await Task.Delay(120);
            var result = await row.ApplyAsync(enable);
            message = result.Message;
            await ReadHardwareStateAsync();
            if (_hardwareReadError is null && row.IsApplied() == enable) return (true, message);
        }

        return (false, string.IsNullOrWhiteSpace(message) ? "o Windows não confirmou o estado pedido." : message);
    }

    private async Task RefreshComponentsOverviewAsync()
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

            var drives = DriveInfo.GetDrives()
                .Where(drive => drive.IsReady && drive.DriveType == DriveType.Fixed && drive.TotalSize > 0)
                .OrderByDescending(drive => drive.TotalSize)
                .ToArray();

            var systemDrive = drives.FirstOrDefault(drive =>
                string.Equals(drive.Name, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase))
                ?? drives.FirstOrDefault();

            if (systemDrive is not null)
            {
                var freePercent = systemDrive.AvailableFreeSpace * 100d / systemDrive.TotalSize;
                ComponentsStorageText.Text = $"{systemDrive.Name.TrimEnd('\\')} com {freePercent:N0}% livre";
                ComponentsStorageStatusText.Text = freePercent < 10 ? "Pouco espaço livre" : "Espaço disponível";
            }
            else
            {
                ComponentsStorageText.Text = "Nenhum volume";
                ComponentsStorageStatusText.Text = "Não confirmado";
            }
        }
        catch (Exception exception)
        {
            ComponentsCpuStatusText.Text = "Leitura indisponível";
            ComponentsGpuStatusText.Text = "Leitura indisponível";
            ComponentsMemoryStatusText.Text = "Leitura indisponível";
            ComponentsStorageStatusText.Text = "Leitura indisponível";
            SetStatus($"Os componentes não foram lidos: {exception.Message}");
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
            await RefreshComponentsOverviewAsync();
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
        string.Create(PortugueseCulture, $"{megabytes / 1024d:0.#} GB");

    private static readonly CultureInfo PortugueseCulture = CultureInfo.GetCultureInfo("pt-BR");
}
