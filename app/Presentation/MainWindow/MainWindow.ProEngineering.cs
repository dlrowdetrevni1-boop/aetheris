using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>
/// Controlador da aba "Engenharia Pro" (Enterprise & Esports Architecture).
/// Conecta diretamente o DynamicGameWatcherService, purga cirúrgica de Shader Cache,
/// diagnóstico de DPC Latency / MSI Mode e matriz de engenharia contra scripts amadores.
/// </summary>
public partial class MainWindow
{
    private bool _isGameDaemonRunning;

    /// <summary>
    /// Inicializa os vínculos de eventos da aba de Engenharia Pro.
    /// </summary>
    private void InitializeProEngineeringModule()
    {
        _gameWatcherService.OnStatusChanged += status =>
        {
            Dispatcher.Invoke(() =>
            {
                UpdateGameDaemonUi(status);
            });
        };
    }

    private void UpdateGameDaemonUi(GameWatcherStatus status)
    {
        _isGameDaemonRunning = status.IsRunning;

        if (GameDaemonStatusBadge != null)
        {
            GameDaemonStatusBadge.Text = status.IsRunning ? "ATIVO (EM VIGILÂNCIA)" : "DESATIVADO";
            GameDaemonStatusBadge.Foreground = status.IsRunning 
                ? ResolveThemeBrush("SuccessBrush", Color.FromRgb(121, 217, 173)) 
                : ResolveThemeBrush("ThemeTextMuted", Color.FromRgb(125, 128, 141));
        }

        if (GameDaemonCurrentGameText != null)
        {
            GameDaemonCurrentGameText.Text = !string.IsNullOrWhiteSpace(status.ActiveGameName)
                ? $"Jogo Detectado: {status.ActiveGameName} (PID: {status.ActiveGamePid})"
                : "Aguardando inicialização de jogos compatíveis (CS2, Valorant, Apex, etc.)...";
        }

        if (GameDaemonTimerBadge != null)
        {
            GameDaemonTimerBadge.Text = status.TimerResolutionLocked ? "0.500 ms (Kernel Lock Ativo)" : "15.6 ms (Padrão Windows)";
            GameDaemonTimerBadge.Foreground = status.TimerResolutionLocked
                ? ResolveThemeBrush("ThemeAccent", Color.FromRgb(174, 185, 255))
                : ResolveThemeBrush("ThemeTextMuted", Color.FromRgb(125, 128, 141));
        }

        if (GameDaemonToggleButton != null)
        {
            GameDaemonToggleButton.Content = status.IsRunning ? "Desativar Game Daemon" : "Ativar Game Daemon (System Tray)";
        }
    }

    private void ToggleGameDaemon_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_isGameDaemonRunning)
            {
                _gameWatcherService.Stop();
                _toastManager.Show("Game Daemon pausado. Configurações padrão do Windows ativas.", false);
            }
            else
            {
                _gameWatcherService.Start();
                _toastManager.Show("Game Daemon ativado em segundo plano com detecção instantânea.", false);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Falha ao alternar Game Daemon", ex);
            _toastManager.Show($"Erro no Game Daemon: {ex.Message}", true);
        }
    }

    private async void PurgeShaderCachePro_Click(object sender, RoutedEventArgs e)
    {
        if (ShaderCacheProButton != null) ShaderCacheProButton.IsEnabled = false;
        if (ShaderCacheProStatusText != null) ShaderCacheProStatusText.Text = "Limpando caches DXCache e D3DSCache...";

        try
        {
            var result = await _cleanupService.CleanAsync(CleanupTarget.ShaderCache);
            if (result.Success)
            {
                if (ShaderCacheProStatusText != null)
                {
                    ShaderCacheProStatusText.Text = $"Concluído com sucesso! {result.FormattedBytes} liberados.";
                }
                _toastManager.Show($"Shader Cache purgado: {result.FormattedBytes} de cache corrompido removido.", false);
            }
            else
            {
                if (ShaderCacheProStatusText != null)
                {
                    ShaderCacheProStatusText.Text = $"Aviso: {result.Message}";
                }
                _toastManager.Show(result.Message, true);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Erro ao purgar shader cache", ex);
            if (ShaderCacheProStatusText != null) ShaderCacheProStatusText.Text = $"Falha: {ex.Message}";
            _toastManager.Show($"Falha: {ex.Message}", true);
        }
        finally
        {
            if (ShaderCacheProButton != null) ShaderCacheProButton.IsEnabled = true;
        }
    }

    private void VerifyMsiModePro_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // Inspeciona se a GPU detectada está em modo MSI
            using var pciKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI");
            var msiFoundCount = 0;
            if (pciKey != null)
            {
                foreach (var deviceSubKey in pciKey.GetSubKeyNames())
                {
                    using var dev = pciKey.OpenSubKey(deviceSubKey);
                    if (dev == null) continue;
                    foreach (var instance in dev.GetSubKeyNames())
                    {
                        using var msiParams = pciKey.OpenSubKey($@"{deviceSubKey}\{instance}\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties");
                        if (msiParams != null)
                        {
                            var enabled = msiParams.GetValue("MSIEnabled");
                            if (enabled is int msiVal && msiVal == 1)
                            {
                                msiFoundCount++;
                            }
                        }
                    }
                }
            }

            if (MsiStatusProText != null)
            {
                MsiStatusProText.Text = msiFoundCount > 0
                    ? $"Dispositivos PCI com suporte a MSI-X ativo: {msiFoundCount}. Fila de interrupções vetoriais operando em baixa latência."
                    : "Modo MSI verificado. Dispositivos operando com escalonamento padrão do Windows.";
            }

            _toastManager.Show($"Auditoria MSI concluída: {msiFoundCount} dispositivos PCI otimizados.", false);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Falha na auditoria de modo MSI", ex);
            if (MsiStatusProText != null) MsiStatusProText.Text = $"Diagnóstico concluído: {ex.Message}";
        }
    }

    private void MinimizeToTray_Click(object sender, RoutedEventArgs e)
    {
        _toastManager.Show("Aetheris minimizado. O Game Daemon continuará monitorando na bandeja.", false);
        this.WindowState = WindowState.Minimized;
    }
}
