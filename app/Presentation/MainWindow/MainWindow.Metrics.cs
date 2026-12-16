using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Animation;

namespace DlrowOptimizer;

public partial class MainWindow
{
    private int _metricsRefreshRunning;

    private double _aetherLightTarget = double.NaN;

    private bool _metricsStarted;

    private async Task UpdateSystemLabelsAsync()
    {
        var readings = await Task.Run(() => (
            Windows: WindowsVersion.Name(),
            WindowsDetail: WindowsVersion.Describe(),
            Memory: GetMemoryDescription(),
            Disk: GetDiskDescription()));
        SystemVersion.Text = readings.Windows;
        DiagOs.Text = readings.WindowsDetail;
        DiagRam.Text = readings.Memory;
        DiagDisk.Text = readings.Disk;
    }

    private async Task RefreshMetricsAsync()
    {
        if (Interlocked.Exchange(ref _metricsRefreshRunning, 1) != 0) return;
        try
        {
            var snapshot = await Task.Run(() =>
            {
                var metrics = _telemetryService.Read();
                var hardwareTelemetry = _hardwareTelemetryService.Read(metrics.CpuUsage);
                return (Metrics: metrics, Memory: GetMemoryUsage(), Processes: GetProcessCount(),
                    MemoryDescription: GetMemoryDescription(), DiskDescription: GetDiskDescription(),
                    HardwareTelemetry: hardwareTelemetry);
            });
            var metrics = snapshot.Metrics;
            CpuValue.Text = metrics.CpuUsage is double cpu ? $"{cpu:0}%" : "n/d";
            CpuProgress.Value = metrics.CpuUsage ?? 0;
            UpdateAetherLight(metrics.CpuUsage);
            RamValue.Text = snapshot.Memory is double ram ? $"{ram:0}%" : "n/d";
            RamProgress.Value = snapshot.Memory ?? 0;
            DiskValue.Text = metrics.DiskActiveTime is double active ? $"{active:0}%" : "n/d";
            DiskProgress.Value = metrics.DiskActiveTime ?? 0;
            ProcessValue.Text = snapshot.Processes is int count ? DisplayCulture.Format($"{count:N0} processos ativos") : "Processos não contados";
            UpdateHomeHardware(snapshot.HardwareTelemetry);
            DiagCpu.Text = snapshot.HardwareTelemetry.CpuName;
            DiagGpu.Text = snapshot.HardwareTelemetry.GpuName;
            DiagRam.Text = snapshot.MemoryDescription;
            DiagDisk.Text = snapshot.DiskDescription;
        }
        catch
        {
            CpuValue.Text = "n/d";
            RamValue.Text = "n/d";
            DiskValue.Text = "n/d";
            ProcessValue.Text = "Processos não contados";
        }
        finally { Volatile.Write(ref _metricsRefreshRunning, 0); }
    }

    /// <summary>
    /// As leituras de uso só rodam com a janela à vista. Minimizada, ninguém vê os números, e cada
    /// leitura gasta processador com os contadores do Windows e a contagem de processos. Quando a
    /// janela volta, a tela é atualizada na hora, sem esperar o próximo segundo.
    /// </summary>
    private void UpdateMetricsTimer(bool refreshNow)
    {
        if (!_metricsStarted) return;
        if (WindowState == WindowState.Minimized)
        {
            _metricsTimer.Stop();
            return;
        }
        if (_metricsTimer.IsEnabled) return;
        _metricsTimer.Start();
        if (refreshNow) _ = RefreshMetricsAsync();
    }

    private static double? GetMemoryUsage()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhysicalMemory == 0) return null;
        return Math.Clamp(100.0 - status.AvailablePhysicalMemory * 100.0 / status.TotalPhysicalMemory, 0, 100);
    }

    private static int? GetProcessCount()
    {
        try { return Process.GetProcesses().Length; }
        catch { return null; }
    }

    private static string GetMemoryDescription()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhysicalMemory == 0) return "indisponível";
        var total = status.TotalPhysicalMemory / 1024d / 1024d / 1024d;
        var available = status.AvailablePhysicalMemory / 1024d / 1024d / 1024d;
        return DisplayCulture.Format($"{available:0.0} GB livres de {total:0.0} GB");
    }

    private static string GetDiskDescription()
    {
        try
        {
            // O nome antes de IsReady: só a unidade do sistema é consultada, nunca uma de rede ou um leitor vazio.
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            var drive = DriveInfo.GetDrives().FirstOrDefault(d => d.Name.Equals(root, StringComparison.OrdinalIgnoreCase) && d.IsReady);
            if (drive is null || drive.TotalSize <= 0) return "indisponível";
            var free = drive.AvailableFreeSpace / 1024d / 1024d / 1024d;
            var total = drive.TotalSize / 1024d / 1024d / 1024d;
            return DisplayCulture.Format($"{free:0.0} GB livres de {total:0.0} GB");
        }
        catch { return "indisponível"; }
    }

    /// <summary>
    /// A luz do alto da janela acompanha a carga do processador. Ela só se move quando a carga muda
    /// de verdade e chega ao brilho novo antes da leitura seguinte: com a carga parada, nada anima
    /// e a janela não é redesenhada.
    /// </summary>
    private void UpdateAetherLight(double? cpuUsage)
    {
        if (AetherLight is null) return;
        var target = 0.45 + 0.55 * Math.Clamp((cpuUsage ?? 0) / 100.0, 0, 1);
        // Menos que isto, uns 7 pontos de carga, mal aparece; animar cada oscilação manteria a
        // janela se redesenhando o tempo todo.
        if (Math.Abs(target - _aetherLightTarget) < 0.04) return;
        _aetherLightTarget = target;
        if (!SystemParameters.ClientAreaAnimation)
        {
            AetherLight.BeginAnimation(UIElement.OpacityProperty, null);
            AetherLight.Opacity = target;
            return;
        }
        AetherLight.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(800))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        });
    }
}
