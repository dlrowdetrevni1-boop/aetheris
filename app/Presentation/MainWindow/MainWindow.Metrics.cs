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

public partial class MainWindow
{
    private TimeSpan _lastCpuTime;
    private DateTime _lastCpuSample = DateTime.UtcNow;
    private int _metricsRefreshRunning;

    private async Task UpdateSystemLabelsAsync()
    {
        var description = RuntimeInformation.OSDescription.Replace("Microsoft ", "", StringComparison.OrdinalIgnoreCase);
        var descriptions = await Task.Run(() => (Memory: GetMemoryDescription(), Disk: GetDiskDescription()));
        SystemVersion.Text = $"{description}, {(Environment.Is64BitOperatingSystem ? "64 bits" : "32 bits")}";
        DiagOs.Text = $"Sistema operacional: {description} · {(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")}";
        DiagRam.Text = $"Memória: {descriptions.Memory}";
        DiagDisk.Text = $"Disco principal: {descriptions.Disk}";
        DiagPower.Text = "Energia: plano equilibrado recomendado";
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
            var storage = metrics.DiskStorageUsage is double used ? $"{used:0}%" : "n/d";
            var throughput = metrics.DiskReadWriteMBps is double io ? DisplayCulture.Format($"{io:0.0} MB/s") : "n/d";
            DiskStorageDetail.Text = $"Ocupação: {storage} · E/S {throughput}";
            ProcessValue.Text = snapshot.Processes is int count ? DisplayCulture.Format($"{count:N0} processos ativos") : "Processos ativos: n/d";
            UpdateHomeHardwareCards(snapshot.HardwareTelemetry);
            UpdateHomeAppliedTweaksCard();
            UpdateHomePowerCard();
            UpdateHomeScoreCard();
            DiagRam.Text = $"Memória: {snapshot.MemoryDescription}";
            DiagDisk.Text = $"Disco principal: {snapshot.DiskDescription}";
        }
        catch
        {
            CpuValue.Text = "n/d";
            RamValue.Text = "n/d";
            DiskValue.Text = "n/d";
            DiskStorageDetail.Text = "Ocupação: n/d · E/S n/d";
            ProcessValue.Text = "Processos ativos: n/d";
        }
        finally { Volatile.Write(ref _metricsRefreshRunning, 0); }
    }

    private double GetCpuUsage()
    {
        var now = DateTime.UtcNow;
        var current = Process.GetCurrentProcess().TotalProcessorTime;
        var elapsedMs = Math.Max(1, (now - _lastCpuSample).TotalMilliseconds);
        var cpuMs = (current - _lastCpuTime).TotalMilliseconds;
        _lastCpuSample = now;
        _lastCpuTime = current;
        return Math.Clamp(cpuMs / (elapsedMs * Environment.ProcessorCount) * 100.0, 0, 100);
    }

    private static double? GetMemoryUsage()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhysicalMemory == 0) return null;
        return Math.Clamp(100.0 - status.AvailablePhysicalMemory * 100.0 / status.TotalPhysicalMemory, 0, 100);
    }

    private static double? GetDiskUsage()
    {
        try
        {
            var drive = DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady && d.Name.Equals(Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase));
            if (drive is null || drive.TotalSize <= 0) return null;
            return Math.Clamp((drive.TotalSize - drive.AvailableFreeSpace) * 100.0 / drive.TotalSize, 0, 100);
        }
        catch { return null; }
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
            var drive = DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady && d.Name.Equals(Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase));
            if (drive is null || drive.TotalSize <= 0) return "indisponível";
            var free = drive.AvailableFreeSpace / 1024d / 1024d / 1024d;
            var total = drive.TotalSize / 1024d / 1024d / 1024d;
            return DisplayCulture.Format($"{free:0.0} GB livres de {total:0.0} GB");
        }
        catch { return "indisponível"; }
    }

    // A luz ambiente da janela acompanha a carga da CPU: repouso = brilho baixo,
    // carga total = brilho pleno. A mudança é lenta para nunca chamar atenção.
    private void UpdateAetherLight(double? cpuUsage)
    {
        if (AetherLight is null) return;
        var target = 0.45 + 0.55 * Math.Clamp((cpuUsage ?? 0) / 100.0, 0, 1);
        if (!SystemParameters.ClientAreaAnimation)
        {
            AetherLight.BeginAnimation(UIElement.OpacityProperty, null);
            AetherLight.Opacity = target;
            return;
        }
        AetherLight.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(target, TimeSpan.FromMilliseconds(1400))
        {
            EasingFunction = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut }
        });
    }
}
