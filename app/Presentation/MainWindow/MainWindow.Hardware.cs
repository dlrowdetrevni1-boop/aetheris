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
/// Hardware: mouse, teclado, polling rate, interrupções e ajustes avançados de CPU.
/// Parte de <see cref="MainWindow"/> extraída do monólito original de 2.841 linhas.
/// </summary>
public partial class MainWindow
{
    private HardwareProfile? _hardwareProfile;

    private AdvancedHardwareState? _advancedHardwareState;

    private bool _synchronizingAdvancedHardwareUi;

    private HardwareOptimizationState? _hardwareState;

    private KernelHardwareState? _kernelHardwareState;

    private bool _synchronizingHardwareUi;

    // Compatibilidade interna: a UI atual usa as páginas dedicadas, sem um painel Hardware duplicado.
    private ToggleButton HardwareMouseToggle => DedicatedMouseToggle;

    private ToggleButton HardwareMouseCurveToggle => DedicatedMouseToggle;

    private ToggleButton HardwareKeyboardToggle => DedicatedKeyboardToggle;

    private ToggleButton HardwareAccessibilityToggle => DedicatedKeyboardToggle;

    private ToggleButton HardwareCoreParkingToggle => DedicatedProcessorToggle;

    private TextBlock HardwareMouseTag => OptimizationStateDetail;

    private TextBlock HardwareMouseCurveTag => OptimizationStateDetail;

    private TextBlock HardwareKeyboardTag => OptimizationStateDetail;

    private TextBlock HardwareAccessibilityTag => OptimizationStateDetail;

    private TextBlock HardwareCoreParkingTag => OptimizationStateDetail;

    private TextBlock HardwareCapabilityText => OptimizationStateDetail;

    private Button ApplyHardwareButton => ApplyOptimizationButton;

    private async Task RefreshAdvancedHardwareStateAsync()
    {
        try
        {
            _advancedHardwareState = await _advancedHardwareService.ReadAsync();
            _synchronizingAdvancedHardwareUi = true;
            ProcessorMmcssToggle.IsChecked = _advancedHardwareState.Mmcss;
            ProcessorBackgroundToggle.IsChecked = _advancedHardwareState.DisableBackgroundApps;
            ProcessorUltimateToggle.IsChecked = _advancedHardwareState.UltimatePerformance;
            ProcessorPriorityToggle.IsChecked = _advancedHardwareState.GamePriority;
            ProcessorPowerThrottleToggle.IsChecked = _advancedHardwareState.PowerThrottlingOff;
            ProcessorCStatesToggle.IsChecked = false;
            _synchronizingAdvancedHardwareUi = false;
        }
        catch (Exception ex)
        {
            _synchronizingAdvancedHardwareUi = false;
            SetStatus($"Não foi possível ler os ajustes avançados de CPU: {ex.Message}");
        }
    }

    private void AdvancedHardwareToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingAdvancedHardwareUi || sender is not ToggleButton toggle || !IsLoaded) return;
        SetStatus($"Ajuste avançado selecionado: {(toggle.IsChecked == true ? "ativar" : "restaurar")}. Clique em aplicar.");
    }

    private async void ApplyAdvancedHardware_Click(object sender, RoutedEventArgs e)
    {
        (string Id, ToggleButton Toggle)[] controls =
        {
            ("Mmcss", ProcessorMmcssToggle), ("DisableBackgroundApps", ProcessorBackgroundToggle),
            ("UltimatePerformance", ProcessorUltimateToggle), ("GamePriority", ProcessorPriorityToggle),
            ("PowerThrottling", ProcessorPowerThrottleToggle), ("CStates", ProcessorCStatesToggle)
        };
        var selected = controls
            .Where(c => c.Toggle.IsEnabled)
            .Where(c => _advancedHardwareState is null || c.Toggle.IsChecked == true != IsAdvancedHardwareItemActive(c.Id))
            .ToList();
        if (selected.Count == 0) { SetStatus("Nenhum ajuste avançado compatível está disponível."); return; }
        _toastManager.Show($"Aplicando {selected.Count} ajuste(s) avançado(s) compatível(is) com o hardware detectado.");
        BeginOperationProgress("Processador", "Aplicando e verificando cada ajuste...");
        var messages = new List<string>();
        var verifiedCount = 0;
        for (var index = 0; index < selected.Count; index++)
        {
            var item = selected[index];
            var requested = item.Toggle.IsChecked == true;
            var basePercent = index * 100d / selected.Count;
            UpdateOperationProgress(basePercent + 10, $"Aplicando {item.Id}...");
            var result = await _advancedHardwareService.ApplyAsync(item.Id, requested);
            await RefreshAdvancedHardwareStateAsync();
            var verified = IsAdvancedHardwareItemActive(item.Id) == requested;

            if (!verified)
            {
                UpdateOperationProgress(basePercent + 45, $"Verificação falhou para {item.Id}; tentando novamente...");
                await Task.Delay(120);
                result = await _advancedHardwareService.ApplyAsync(item.Id, requested);
                await RefreshAdvancedHardwareStateAsync();
                verified = IsAdvancedHardwareItemActive(item.Id) == requested;
            }

            if (verified) verifiedCount++;
            messages.Add(verified ? result.Message : $"{item.Id}: o Windows não confirmou o estado solicitado após duas tentativas.");
            UpdateOperationProgress((index + 1) * 100d / selected.Count, verified ? $"{item.Id}: confirmado." : $"{item.Id}: não confirmado.");
        }
        await RefreshAdvancedHardwareStateAsync();
        await CompleteOperationProgressAsync("Processador", $"{verifiedCount}/{selected.Count} ajustes confirmados pelo Windows.", verifiedCount == selected.Count);
        SetBusy(false, "CPU atualizada");
        var summary = string.Join(" ", messages);
        SetStatus(summary);
        _toastManager.Show(summary, messages.Any(m => m.Contains("não", StringComparison.OrdinalIgnoreCase) || m.Contains("erro", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Aplica de forma unificada todas as otimizações de CPU selecionadas (Core Parking, Energia, MMCSS e Prioridades).
    /// </summary>
    private async void ApplyProcessorUnified_Click(object sender, RoutedEventArgs e)
    {
        SetBusy(true, "Aplicando otimizações do processador...");
        var messages = new List<string>();

        try
        {
            // 1. Aplica Core Parking via HardwareService se aplicável
            if (DedicatedProcessorToggle.IsChecked != (_hardwareState?.CoreParkingDisabled == true))
            {
                var coreResult = await _hardwareService.ApplyAsync(HardwareOptimizationItem.CoreParking, DedicatedProcessorToggle.IsChecked == true);
                messages.Add(coreResult.Message);
            }

            // 2. Aplica ajustes avançados (MMCSS, Ultimate Performance, Prioridade, PowerThrottling, Background)
            (string Id, ToggleButton Toggle)[] controls =
            {
                ("Mmcss", ProcessorMmcssToggle),
                ("DisableBackgroundApps", ProcessorBackgroundToggle),
                ("UltimatePerformance", ProcessorUltimateToggle),
                ("GamePriority", ProcessorPriorityToggle),
                ("PowerThrottling", ProcessorPowerThrottleToggle),
                ("CStates", ProcessorCStatesToggle)
            };

            foreach (var item in controls)
            {
                if (!item.Toggle.IsEnabled) continue;
                bool isCurrentlyActive = IsAdvancedHardwareItemActive(item.Id);
                bool requested = item.Toggle.IsChecked == true;
                if (_advancedHardwareState is null || requested != isCurrentlyActive)
                {
                    var advResult = await _advancedHardwareService.ApplyAsync(item.Id, requested);
                    messages.Add(advResult.Message);
                }
            }

            await RefreshHardwareStateAsync();
            await RefreshAdvancedHardwareStateAsync();

            if (messages.Count == 0)
            {
                SetStatus("Otimizações de CPU já sincronizadas com o hardware.");
                _toastManager.Show("Nenhuma alteração pendente nas categorias do processador.");
            }
            else
            {
                var summary = string.Join(" | ", messages);
                SetStatus($"CPU configurada: {messages.Count} ajuste(s) aplicados.");
                LastActionText.Text = "Otimizações de CPU aplicadas";
                LastActionDetail.Text = summary;
                _toastManager.Show($"Processador otimizado com sucesso ({messages.Count} categoria(s) sincronizadas).");
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Erro ao aplicar otimizações de processador: {ex.Message}");
            _toastManager.Show($"Falha na aplicação de CPU: {ex.Message}", true);
        }
        finally
        {
            SetBusy(false, "Processador pronto");
        }
    }

    private bool IsAdvancedHardwareItemActive(string id) => id switch
    {
        "Mmcss" => _advancedHardwareState?.Mmcss == true,
        "DisableBackgroundApps" => _advancedHardwareState?.DisableBackgroundApps == true,
        "UltimatePerformance" => _advancedHardwareState?.UltimatePerformance == true,
        "GamePriority" => _advancedHardwareState?.GamePriority == true,
        "PowerThrottling" => _advancedHardwareState?.PowerThrottlingOff == true,
        "CStates" => false,
        _ => false
    };

    private async Task LoadHardwareProfileAsync()
    {
        try
        {
            _hardwareProfile = await _hardwareDetector.DetectAsync();
            _hardwareTelemetryService.SetProfile(_hardwareProfile);
            UpdateGpuDetectionUi(_hardwareProfile);
            await RefreshGpuStateAsync();
            var amdCpuAllowed = _hardwareProfile.IsAmdCpu;
            ProcessorSpeedStepToggle.IsEnabled = amdCpuAllowed;
            ProcessorSpeedStepToggle.ToolTip = amdCpuAllowed ? "Compatível com processador AMD." : "Incompatível: requer Processador AMD.";
        }
        catch (Exception exception)
        {
            SetStatus($"Hardware Guard indisponível: {exception.Message}");
        }
    }

    private async Task RefreshHardwareStateAsync()
    {
        try
        {
            _hardwareState = await _hardwareService.ReadAsync();
            var kernelState = await _hardwareService.ReadKernelStateAsync();
            _kernelHardwareState = kernelState;
            _synchronizingHardwareUi = true;
            HardwareMouseToggle.IsChecked = _hardwareState.MouseAccelerationOff;
            MousePointerSpeedToggle.IsChecked = _hardwareState.MousePointerSpeedNeutral;
            // A curva MarkC não tem controle próprio na UI e não deve sobrescrever o toggle de aceleração.
            HardwareKeyboardToggle.IsChecked = _hardwareState.KeyboardResponseOptimized;
            HardwareAccessibilityToggle.IsChecked = _hardwareState.AccessibilityFiltersOff;
            HardwareCoreParkingToggle.IsChecked = _hardwareState.CoreParkingDisabled;
            DedicatedMouseToggle.IsChecked = _hardwareState.MouseAccelerationOff;
            DedicatedKeyboardToggle.IsChecked = _hardwareState.KeyboardResponseOptimized;
            DedicatedProcessorToggle.IsChecked = _hardwareState.CoreParkingDisabled;
            MouseIrqToggle.IsChecked = kernelState.IrqPriority;
            MouseUsbSuspendToggle.IsChecked = kernelState.UsbSelectiveSuspendDisabled;
            KeyboardBufferToggle.IsChecked = kernelState.KeyboardBufferOptimized;
            ProcessorCStatesToggle.IsChecked = kernelState.CStatesUnlocked;
            _synchronizingHardwareUi = false;
            HardwareMouseTag.Text = _hardwareState.MouseAccelerationOff ? "Já ativado no Windows" : "Não aplicado";
            HardwareMouseCurveTag.Text = _hardwareState.MouseLinearCurveApplied ? "Detectado no Windows" : "Não aplicado / requer validação";
            HardwareKeyboardTag.Text = _hardwareState.KeyboardResponseOptimized ? "Já ativado no Windows" : "Não aplicado";
            HardwareAccessibilityTag.Text = _hardwareState.AccessibilityFiltersOff ? "Já desativado no Windows" : "Filtros no padrão";
            HardwareCoreParkingTag.Text = _hardwareState.CoreParkingDisabled ? "Já aplicado no plano atual" : "Padrão do Windows";
            HardwareCapabilityText.Text = "Mouse, teclado e CPU consultados no Windows · ajustes de BIOS/firmware permanecem intocados.";
        }
        catch (Exception exception)
        {
            _synchronizingHardwareUi = false;
            HardwareCapabilityText.Text = $"Não foi possível consultar hardware: {exception.Message}";
        }
    }

    private void HardwareToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingHardwareUi || sender is not ToggleButton toggle) return;
        SetStatus($"Seleção de hardware alterada: {(toggle.IsChecked == true ? "ativar" : "restaurar")}. Clique em Aplicar hardware para confirmar.");
    }

    private void DedicatedToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingHardwareUi || sender is not ToggleButton toggle) return;
        _synchronizingHardwareUi = true;
        switch (toggle.Tag?.ToString())
        {
            case "UnsupportedHags":
                _synchronizingControllerUi = true;
                Opt24HagsToggle.IsChecked = toggle.IsChecked;
                _synchronizingControllerUi = false;
                SetStatus("HAGS selecionado. Abra Optimization e clique em Aplicar alterações para confirmar.");
                _toastManager.Show("HAGS pertence à aba Optimization; nada foi aplicado ainda.");
                _synchronizingHardwareUi = false;
                return;
            case "UnsupportedIrq":
            case "UnsupportedUsbSuspend":
            case "UnsupportedBuffer":
                _synchronizingHardwareUi = false;
                SetStatus($"{toggle.Tag}: seleção preservada. Clique em Aplicar para gravar no Windows.");
                _toastManager.Show("Alteração pendente; nada foi escrito ainda.");
                return;
            case "UnsupportedPolling":
            case "UnsupportedSpeedStep":
            case "UnsupportedCStates":
            case "UnsupportedTimer":
                _synchronizingHardwareUi = false;
                SetStatus("A seleção foi preservada, mas este recurso depende do BIOS/driver e será apenas informativo.");
                return;
            case "Mouse": HardwareMouseToggle.IsChecked = toggle.IsChecked; break;
            case "Keyboard": HardwareKeyboardToggle.IsChecked = toggle.IsChecked; break;
            case "Processor": HardwareCoreParkingToggle.IsChecked = toggle.IsChecked; break;
        }
        _synchronizingHardwareUi = false;
        SetStatus($"Seleção de hardware alterada: {(toggle.IsChecked == true ? "ativar" : "restaurar")}. Clique em aplicar para confirmar.");
    }

    private async void ApplyDedicatedHardware_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag?.ToString() is string target)
        {
            _synchronizingHardwareUi = true;
            if (target == "Mouse") HardwareMouseToggle.IsChecked = DedicatedMouseToggle.IsChecked;
            if (target == "Keyboard") HardwareKeyboardToggle.IsChecked = DedicatedKeyboardToggle.IsChecked;
            if (target == "Processor") HardwareCoreParkingToggle.IsChecked = DedicatedProcessorToggle.IsChecked;
            _synchronizingHardwareUi = false;
        }
        await Task.Yield();
        ApplyHardware_Click(sender, e);
    }

    private async void ApplyHardware_Click(object sender, RoutedEventArgs e)
    {
        var actions = new (HardwareOptimizationItem Item, bool Enabled)[]
        {
            (HardwareOptimizationItem.MouseAcceleration, HardwareMouseToggle.IsChecked == true),
            (HardwareOptimizationItem.MousePointerSpeed, MousePointerSpeedToggle.IsChecked == true),
            (HardwareOptimizationItem.MouseLinearCurve, HardwareMouseCurveToggle.IsChecked == true),
            (HardwareOptimizationItem.MouseIrqPriority, MouseIrqToggle.IsChecked == true),
            (HardwareOptimizationItem.UsbSelectiveSuspend, MouseUsbSuspendToggle.IsChecked == true),
            (HardwareOptimizationItem.KeyboardBufferSize, KeyboardBufferToggle.IsChecked == true),
            (HardwareOptimizationItem.KeyboardResponse, HardwareKeyboardToggle.IsChecked == true),
            (HardwareOptimizationItem.AccessibilityFilters, HardwareAccessibilityToggle.IsChecked == true),
            (HardwareOptimizationItem.CStatesControl, ProcessorCStatesToggle.IsChecked == true),
            (HardwareOptimizationItem.CoreParking, HardwareCoreParkingToggle.IsChecked == true)
        };
        var selected = actions
        .Where(action => action.Item != HardwareOptimizationItem.MouseLinearCurve)
        .Where(action => _hardwareState is null || action.Enabled != IsHardwareItemActive(action.Item))
        .ToList();
        if (selected.Count == 0) { SetStatus("Nenhuma alteração de hardware selecionada"); return; }
        _toastManager.Show("Aplicando as alterações selecionadas de mouse, teclado e CPU compatíveis com o sistema.");
        BeginOperationProgress("Hardware", "Aplicando e verificando cada função...");
        ApplyHardwareButton.IsEnabled = false;
        var messages = new List<string>();
        var verifiedCount = 0;
        try
        {
            for (var index = 0; index < selected.Count; index++)
            {
                var action = selected[index];
                var basePercent = index * 100d / selected.Count;
                UpdateOperationProgress(basePercent + 10, $"Aplicando {action.Item}...");
                var result = await _hardwareService.ApplyAsync(action.Item, action.Enabled);
                await RefreshHardwareStateAsync();
                var verified = IsHardwareItemActive(action.Item) == action.Enabled;

                if (!verified)
                {
                    UpdateOperationProgress(basePercent + 45, $"Verificação falhou para {action.Item}; tentando novamente...");
                    await Task.Delay(120);
                    result = await _hardwareService.ApplyAsync(action.Item, action.Enabled);
                    await RefreshHardwareStateAsync();
                    verified = IsHardwareItemActive(action.Item) == action.Enabled;
                }

                if (verified) verifiedCount++;
                messages.Add(verified
                    ? result.Message
                    : $"{action.Item}: o Windows não confirmou o estado solicitado após duas tentativas.");
                UpdateOperationProgress((index + 1) * 100d / selected.Count, verified ? $"{action.Item}: confirmado." : $"{action.Item}: não confirmado.");
            }

            await RefreshHardwareStateAsync();
            var allVerified = verifiedCount == selected.Count;
            await CompleteOperationProgressAsync("Hardware", $"{verifiedCount}/{selected.Count} funções confirmadas pelo Windows.", allVerified);
        }
        catch (Exception exception)
        {
            try { await RefreshHardwareStateAsync(); }
            catch (Exception refreshException) { Trace.WriteLine($"[dlrow] Falha ao atualizar estado após erro de hardware: {refreshException.Message}"); }

            var detail = $"A aplicação foi interrompida após {verifiedCount}/{selected.Count} funções confirmadas. Algumas alterações podem ter sido aplicadas; confira o estado antes de tentar novamente. Detalhe: {exception.Message}";
            SetStatus(detail);
            _toastManager.Show("Falha durante a aplicação de hardware. O estado foi relido quando possível; confira os detalhes.", true);
            await CompleteOperationProgressAsync("Hardware — verificação necessária", detail, false);
            return;
        }
        finally
        {
            ApplyHardwareButton.IsEnabled = true;
            SetBusy(false, "Hardware atualizado");
        }
        LastActionText.Text = "Hardware consultado e atualizado";
        var hardwareSummary = string.Join(" ", messages);
        LastActionDetail.Text = hardwareSummary;
        _toastManager.Show(hardwareSummary, messages.Any(message => message.Contains("não", StringComparison.OrdinalIgnoreCase) || message.Contains("erro", StringComparison.OrdinalIgnoreCase) || message.Contains("permissão", StringComparison.OrdinalIgnoreCase)));
    }

    private bool IsHardwareItemActive(HardwareOptimizationItem item) => item switch
    {
        HardwareOptimizationItem.MouseAcceleration => _hardwareState?.MouseAccelerationOff == true,
        HardwareOptimizationItem.MousePointerSpeed => _hardwareState?.MousePointerSpeedNeutral == true,
        HardwareOptimizationItem.MouseLinearCurve => _hardwareState?.MouseLinearCurveApplied == true,
        HardwareOptimizationItem.MouseIrqPriority => _kernelHardwareState?.IrqPriority == true,
        HardwareOptimizationItem.UsbSelectiveSuspend => _kernelHardwareState?.UsbSelectiveSuspendDisabled == true,
        HardwareOptimizationItem.KeyboardBufferSize => _kernelHardwareState?.KeyboardBufferOptimized == true,
        HardwareOptimizationItem.KeyboardResponse => _hardwareState?.KeyboardResponseOptimized == true,
        HardwareOptimizationItem.AccessibilityFilters => _hardwareState?.AccessibilityFiltersOff == true,
        HardwareOptimizationItem.CStatesControl => _kernelHardwareState?.CStatesUnlocked == true,
        HardwareOptimizationItem.CoreParking => _hardwareState?.CoreParkingDisabled == true,
        _ => false
    };

    private async Task RefreshComponentsOverviewAsync()
    {
        try
        {
            var profile = _hardwareProfile ?? await _hardwareDetector.DetectAsync();
            _hardwareProfile = profile;

            ComponentsCpuNameText.Text = profile.CpuName;
            ComponentsCpuStatusText.Text = profile.CpuName.Contains("não identificado", StringComparison.OrdinalIgnoreCase)
                ? "Estado: não confirmado"
                : "Estado: detectado pelo Windows";

            ComponentsGpuNameText.Text = profile.GpuName;
            ComponentsGpuStatusText.Text = profile.GpuName.Contains("não identificada", StringComparison.OrdinalIgnoreCase)
                ? "Estado: não confirmado"
                : "Estado: detectado pelo Windows";

            var memory = await _memoryService.ReadStateAsync();
            if (memory.TotalMb > 0)
            {
                ComponentsMemoryText.Text = $"{memory.TotalMb:N0} MB";
                ComponentsMemoryStatusText.Text = $"Estado: {memory.UsagePercent:N0}% em uso";
            }
            else
            {
                ComponentsMemoryText.Text = "Não disponível";
                ComponentsMemoryStatusText.Text = "Estado: não confirmado";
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
                ComponentsStorageText.Text = $"{systemDrive.Name.TrimEnd('\\')} · {freePercent:N0}% livre";
                ComponentsStorageStatusText.Text = freePercent < 10
                    ? "Estado: pouco espaço livre"
                    : "Estado: espaço disponível";
            }
            else
            {
                ComponentsStorageText.Text = "Nenhum volume";
                ComponentsStorageStatusText.Text = "Estado: não confirmado";
            }
        }
        catch (Exception exception)
        {
            ComponentsCpuStatusText.Text = "Estado: leitura indisponível";
            ComponentsGpuStatusText.Text = "Estado: leitura indisponível";
            ComponentsMemoryStatusText.Text = "Estado: leitura indisponível";
            ComponentsStorageStatusText.Text = "Estado: leitura indisponível";
            SetStatus($"Diagnóstico de componentes indisponível: {exception.Message}");
        }
    }

    private async void RefreshComponents_Click(object sender, RoutedEventArgs e)
    {
        SetBusy(true, "Atualizando diagnóstico dos componentes...");
        try
        {
            _hardwareDetector.Invalidate();
            _hardwareProfile = await _hardwareDetector.DetectAsync();
            _hardwareTelemetryService.SetProfile(_hardwareProfile);
            await RefreshHardwareStateAsync();
            await RefreshAdvancedHardwareStateAsync();
            await RefreshComponentsOverviewAsync();
            SetStatus("Diagnóstico dos componentes atualizado. Nenhuma configuração foi alterada.");
        }
        finally
        {
            SetBusy(false, "Componentes atualizados");
        }
    }
}
