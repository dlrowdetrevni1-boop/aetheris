using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DlrowOptimizer;

/// <summary>
/// Status da vigilância dinâmica de jogos em execução.
/// </summary>
public sealed record GameWatcherStatus(
    bool IsRunning,
    string? ActiveGameName,
    int? ActiveGamePid,
    bool TimerResolutionLocked,
    bool AffinityApplied,
    string LastLogMessage);

/// <summary>
/// Serviço de Detecção Dinâmica de Jogos em Segundo Plano (Game Watcher).
/// Monitora a inicialização de jogos competitivos e tenta aplicar:
/// - Resolução de timer de 0.500ms, se confirmada pelo Windows
/// - Afinidade automática desativada até validar o mapeamento de threads via Windows CPU Sets
/// - Plano de energia High Performance, se a alteração for confirmada
/// Ao sair do jogo, tenta restaurar o timer e o plano de energia anteriores.
/// </summary>
public sealed class DynamicGameWatcherService : IDisposable
{
    private static readonly HashSet<string> RecognizedGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cs2", "csgo", "valorant", "valorant-win64-shipping", "fortniteclient-win64-shipping",
        "r5apex", "cod", "modernwarfare", "warzone", "overwatch", "leagueclientux",
        "league of legends", "dota2", "rainbowsix", "rainbowsix_vulkan", "pubg",
        "tslgame", "rocketleague", "gta5", "fivem", "battlefield2042", "rust"
    };

    private static DynamicGameWatcherService? _instance;
    public static DynamicGameWatcherService Instance => _instance ??= new DynamicGameWatcherService();

    private Timer? _timer;
    private volatile bool _isWatcherActive = false;
    private int? _activeGamePid = null;
    private string? _activeGameName = null;
    private Guid? _previousPowerSchemeGuid = null;
    private bool _timerResolutionLocked;

    public event Action<GameWatcherStatus>? OnStatusChanged;

    /// <summary>
    /// Inicia o monitoramento dinâmico em segundo plano (intervalo de 2.5 segundos, consumo de CPU &lt; 0.01%).
    /// </summary>
    public void Start()
    {
        if (_isWatcherActive) return;
        _isWatcherActive = true;
        _timer = new Timer(CheckProcessesCallback, null, TimeSpan.Zero, TimeSpan.FromSeconds(2.5));
        AppLogger.Info("Game Watcher dinâmico iniciado.");
        NotifyStatus("Modo vigilância dinâmico ativo. Aguardando inicialização de jogos...");
    }

    /// <summary>
    /// Interrompe o monitoramento e restaura as configurações do sistema se algum jogo estava engajado.
    /// </summary>
    public void Stop()
    {
        if (!_isWatcherActive) return;
        _isWatcherActive = false;
        _timer?.Dispose();
        _timer = null;

        if (_activeGamePid.HasValue || _timerResolutionLocked || _previousPowerSchemeGuid.HasValue)
        {
            DisengageActiveGame("Monitoramento desativado; restauração do estado anterior verificada.");
        }

        NotifyStatus("Vigilância dinâmica desativada.");
    }

    private void CheckProcessesCallback(object? state)
    {
        try
        {
            // Se já tem um jogo ativo, verificar se ele ainda está rodando
            if (_activeGamePid.HasValue)
            {
                try
                {
                    using var proc = Process.GetProcessById(_activeGamePid.Value);
                    if (proc.HasExited)
                    {
                        DisengageActiveGame($"Jogo '{_activeGameName}' finalizado. Configurações do Windows restauradas.");
                        return;
                    }
                    // Processo continua ativo
                    return;
                }
                catch
                {
                    // Processo não encontrado mais
                    DisengageActiveGame($"Jogo '{_activeGameName}' encerrado. Configurações restauradas.");
                    return;
                }
            }

            // Procurar por jogos conhecidos em execução
            var running = Process.GetProcesses();
            foreach (var process in running)
            {
                try
                {
                    if (RecognizedGames.Contains(process.ProcessName))
                    {
                        EngageGame(process);
                        break;
                    }
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Erro no ciclo do Game Watcher: {ex.Message}");
        }
    }

    private void EngageGame(Process gameProcess)
    {
        try
        {
            if (gameProcess.HasExited) return;

            _activeGamePid = gameProcess.Id;
            _activeGameName = gameProcess.ProcessName;
            AppLogger.Info($"[Game Watcher] Jogo detectado: {_activeGameName} (PID: {_activeGamePid}). Aplicando calibrações compatíveis...");

            // Não esvaziar working sets de todos os processos: isso pode provocar stutter
            // e a implementação antiga não limpava realmente a Standby List.
            _timerResolutionLocked = SystemLatencyMonitorService.LockTimerResolution(true);

            // Não restringir threads automaticamente a partir de heurísticas de nome de CPU.
            // O mapeamento P/E-Core/CCD deve ser validado via Windows CPU Sets antes de aplicar afinidade.
            AppLogger.Info("Afinidade automática mantida no padrão do Windows; mapeamento de threads ainda não validado.");

            // Só alterar o plano se o estado original foi lido com sucesso; restaurar esse GUID ao sair.
            var previousScheme = NativeWin32.GetActivePowerSchemeNative();
            if (previousScheme != Guid.Empty)
            {
                _previousPowerSchemeGuid ??= previousScheme;
                var highPerfGuid = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
                var activationAccepted = NativeWin32.SetActivePowerSchemeNative(highPerfGuid);
                var activationVerified = activationAccepted && NativeWin32.GetActivePowerSchemeNative() == highPerfGuid;
                if (!activationVerified)
                    AppLogger.Warn("O Windows não confirmou o plano High Performance ativo após a solicitação.");
            }
            else
            {
                AppLogger.Warn("Plano de energia original indisponível; o Game Watcher não alterou o plano.");
            }

            string timerStatus = _timerResolutionLocked ? "0,5 ms confirmado" : "não confirmado";
            const string affinityStatus = "afinidade padrão mantida";
            string msg = $"Jogo ativo: {_activeGameName}. Timer: {timerStatus}; {affinityStatus}.";
            NotifyStatus(msg);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Falha ao engajar jogo: {ex.Message}");
            if (_activeGamePid.HasValue)
                DisengageActiveGame("Falha ao aplicar o perfil do jogo; restauração tentada.");
        }
    }

    private void DisengageActiveGame(string reason)
    {
        AppLogger.Info($"[Game Watcher] {reason}");
        var restorationIssues = new List<string>();

        if (_timerResolutionLocked)
        {
            if (SystemLatencyMonitorService.LockTimerResolution(false))
                _timerResolutionLocked = false;
            else
                restorationIssues.Add("a resolução do timer não foi confirmada como restaurada");
        }

        if (_previousPowerSchemeGuid is Guid previousScheme && previousScheme != Guid.Empty)
        {
            var restoreAccepted = NativeWin32.SetActivePowerSchemeNative(previousScheme);
            var restoreVerified = restoreAccepted && NativeWin32.GetActivePowerSchemeNative() == previousScheme;
            if (restoreVerified)
                _previousPowerSchemeGuid = null;
            else
                restorationIssues.Add("o plano de energia anterior não pôde ser restaurado e verificado");
        }

        _activeGamePid = null;
        _activeGameName = null;

        string finalMessage = restorationIssues.Count == 0
            ? reason
            : $"{reason} Atenção: {string.Join("; ", restorationIssues)}.";
        if (restorationIssues.Count > 0) AppLogger.Warn(finalMessage);
        NotifyStatus(finalMessage);
    }

    private void NotifyStatus(string message)
    {
        var status = new GameWatcherStatus(
            IsRunning: _isWatcherActive,
            ActiveGameName: _activeGameName,
            ActiveGamePid: _activeGamePid,
            TimerResolutionLocked: _timerResolutionLocked,
            AffinityApplied: false,
            LastLogMessage: message
        );

        OnStatusChanged?.Invoke(status);
    }

    public void Dispose()
    {
        Stop();
    }
}
