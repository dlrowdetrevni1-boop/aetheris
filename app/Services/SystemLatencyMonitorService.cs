using System;

namespace DlrowOptimizer;

/// <summary>
/// Serviço de consultas e controle de resolução do timer do Windows.
/// O código não afirma medir latência DPC/ISR nem purgar a Standby List.
/// </summary>
public sealed class SystemLatencyMonitorService
{
    private static bool _isTimerResolutionLocked;

    /// <summary>
    /// Consulta o estado atual da resolução do timer do Windows.
    /// </summary>
    public static (double minMs, double maxMs, double currentMs, bool isLocked) GetTimerResolution()
    {
        var (min, max, cur) = NativeWin32.GetKernelTimerResolution();
        return (min, max, cur, _isTimerResolutionLocked);
    }

    /// <summary>
    /// Trava a resolução do timer do kernel em 0.500ms para menor input lag em jogos.
    /// </summary>
    public static bool LockTimerResolution(bool enable)
    {
        bool success = NativeWin32.SetKernelTimerResolution(enable, out double current);
        if (success && enable && current > 0.501)
        {
            var released = NativeWin32.SetKernelTimerResolution(false, out _);
            _isTimerResolutionLocked = false;
            AppLogger.Warn($"O Windows aceitou a solicitação, mas a resolução atual é {current:F3}ms; o alvo de 0,500ms não foi confirmado. Liberação da solicitação: {(released ? "confirmada" : "não confirmada")}.");
            return false;
        }

        if (success)
        {
            _isTimerResolutionLocked = enable;
            AppLogger.Info($"Solicitação de resolução do timer {(enable ? "confirmada em até 0,500ms" : "liberada")}. Resolução atual: {current:F3}ms.");
        }
        else
        {
            AppLogger.Warn("Falha ao modificar a resolução do timer via NtSetTimerResolution.");
        }
        return success;
    }


}
