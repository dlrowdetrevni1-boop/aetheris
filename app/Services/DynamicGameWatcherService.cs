using Microsoft.Win32.SafeHandles;

namespace DlrowOptimizer;

/// <summary>
/// O estado do acompanhamento de jogos. <see cref="PlanSwitched"/> diz se o Windows confirmou o
/// plano Alto desempenho para o jogo em <see cref="ActiveGameName"/>.
/// </summary>
public sealed record GameWatcherStatus(
    bool IsRunning,
    string? ActiveGameName,
    int? ActiveGamePid,
    bool PlanSwitched,
    string Message);

/// <summary>
/// Acompanha os processos enquanto o Aetheris está aberto. Quando um jogo do
/// <see cref="GameCatalog"/> abre, ativa o plano de energia Alto desempenho; quando ele fecha,
/// devolve o plano que estava ativo antes.
///
/// O acompanhamento não pede outra resolução de timer: desde o Windows 10 2004 o pedido de um
/// processo não vale para os outros, então um pedido feito pelo Aetheris não chega ao jogo. A
/// afinidade e a prioridade do jogo também ficam como o Windows definiu.
/// </summary>
public sealed class DynamicGameWatcherService : IDisposable
{
    /// <summary>Plano Alto desempenho do Windows (SCHEME_MIN).</summary>
    private static readonly Guid HighPerformanceScheme = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(2.5);

    private static DynamicGameWatcherService? _instance;

    public static DynamicGameWatcherService Instance => _instance ??= new DynamicGameWatcherService();

    // Protege o estado abaixo: Start e Stop vêm da interface, a verificação vem do timer.
    private readonly object _gate = new();
    private Timer? _timer;
    private bool _isWatcherActive;
    private int? _activeGamePid;
    // Segura o processo do jogo: enquanto o handle está aberto, o identificador não vai para outro processo.
    private SafeProcessHandle? _activeGameHandle;
    private string? _activeGameName;
    private Guid? _previousScheme;
    private bool _planSwitched;

    /// <summary>Disparado fora da thread da interface, a cada mudança de estado.</summary>
    public event Action<GameWatcherStatus>? OnStatusChanged;

    public bool IsRunning
    {
        get { lock (_gate) return _isWatcherActive; }
    }

    public void Start()
    {
        GameWatcherStatus status;
        lock (_gate)
        {
            if (_isWatcherActive) return;
            _isWatcherActive = true;
            _timer = new Timer(CheckProcesses, null, TimeSpan.Zero, CheckInterval);
            AppLogger.Info("Acompanhamento de jogos iniciado.");
            status = Snapshot("Acompanhando os jogos abertos.");
        }

        OnStatusChanged?.Invoke(status);
    }

    /// <summary>Para o acompanhamento e devolve o plano de energia anterior, se um jogo o tinha trocado.</summary>
    public void Stop()
    {
        GameWatcherStatus status;
        lock (_gate)
        {
            if (!_isWatcherActive) return;
            _isWatcherActive = false;
            _timer?.Dispose();
            _timer = null;

            var message = _activeGamePid.HasValue || _previousScheme.HasValue
                ? Disengage("Acompanhamento desligado.")
                : "Acompanhamento desligado.";
            AppLogger.Info("Acompanhamento de jogos encerrado.");
            status = Snapshot(message);
        }

        OnStatusChanged?.Invoke(status);
    }

    private void CheckProcesses(object? state)
    {
        // Uma verificação que ainda não terminou dispensa a seguinte.
        if (!Monitor.TryEnter(_gate)) return;

        GameWatcherStatus? status = null;
        try
        {
            if (!_isWatcherActive) return;

            if (_activeGameHandle is { } handle)
            {
                var ended = GameProcesses.HasEnded(handle);
                if (ended == false) return;

                // Sem resposta do Windows o acompanhamento solta o jogo e devolve o plano: nunca fica preso a ele.
                status = Snapshot(Disengage(ended == true
                    ? $"{_activeGameName} foi fechado."
                    : $"O Windows parou de informar se {_activeGameName} está aberto."));
            }
            else if (GameProcesses.OpenFirstWatched() is { } game)
            {
                status = Snapshot(Engage(game.Name, game.Pid, game.Handle));
            }
        }
        catch (Exception exception)
        {
            AppLogger.Warn($"Erro no acompanhamento de jogos: {exception.Message}");
        }
        finally
        {
            Monitor.Exit(_gate);
        }

        if (status is not null) OnStatusChanged?.Invoke(status);
    }

    /// <summary>
    /// Troca para o plano Alto desempenho, guardando o plano anterior. A troca só conta quando
    /// o Windows confirma o novo plano na releitura.
    /// </summary>
    private string Engage(string name, int pid, SafeProcessHandle handle)
    {
        _activeGameName = name;
        _activeGamePid = pid;
        _activeGameHandle = handle;
        _planSwitched = false;

        var current = NativeWin32.GetActivePowerSchemeNative();
        if (current == Guid.Empty)
        {
            AppLogger.Warn("Plano de energia atual não lido; o acompanhamento de jogos não trocou o plano.");
            return $"{name} foi aberto. O Windows não informou o plano de energia atual, então ele ficou como estava.";
        }

        if (current == HighPerformanceScheme)
        {
            _planSwitched = true;
            return $"{name} foi aberto. O plano Alto desempenho já estava ativo.";
        }

        var accepted = NativeWin32.SetActivePowerSchemeNative(HighPerformanceScheme);
        if (accepted && NativeWin32.GetActivePowerSchemeNative() == HighPerformanceScheme)
        {
            _previousScheme = current;
            _planSwitched = true;
            AppLogger.Info($"Jogo detectado: {name} (processo {pid}). Plano Alto desempenho ativado.");
            return $"{name} foi aberto. Plano Alto desempenho ativado.";
        }

        AppLogger.Warn($"Jogo detectado: {name} (processo {pid}). O Windows não ativou o plano Alto desempenho.");
        return $"{name} foi aberto, mas o Windows não ativou o plano Alto desempenho.";
    }

    private string Disengage(string reason)
    {
        var message = reason;
        if (_previousScheme is { } previous)
        {
            var accepted = NativeWin32.SetActivePowerSchemeNative(previous);
            if (accepted && NativeWin32.GetActivePowerSchemeNative() == previous)
            {
                _previousScheme = null;
                message = $"{reason} O plano de energia anterior voltou.";
            }
            else
            {
                // Mantém o plano guardado: a próxima parada tenta de novo.
                AppLogger.Warn("O plano de energia anterior não foi restaurado pelo acompanhamento de jogos.");
                message = $"{reason} O Windows não restaurou o plano de energia anterior; escolha o plano em Otimizações, aba Energia.";
            }
        }

        _activeGameHandle?.Dispose();
        _activeGameHandle = null;
        _activeGamePid = null;
        _activeGameName = null;
        _planSwitched = false;
        AppLogger.Info($"Acompanhamento de jogos: {message}");
        return message;
    }

    private GameWatcherStatus Snapshot(string message) =>
        new(_isWatcherActive, _activeGameName, _activeGamePid, _planSwitched, message);

    public void Dispose() => Stop();
}
