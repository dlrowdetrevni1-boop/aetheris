using System.ComponentModel;

namespace DlrowOptimizer;

/// <summary>
/// Um jogo na lista da tela Jogos: o que foi encontrado dele neste PC e os processos abertos agora.
/// </summary>
public sealed class GameEntryViewModel(GameDefinition game) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public GameDefinition Game { get; } = game;

    public string Name => Game.Name;

    public GameInstall? Install { get; private set; }

    /// <summary>O arquivo de configuração do jogo existe neste PC, mesmo sem a instalação ter sido encontrada.</summary>
    public bool HasConfigFile { get; private set; }

    public IReadOnlyList<int> ProcessIds { get; private set; } = [];

    public bool IsRunning => ProcessIds.Count > 0;

    /// <summary>Falso até a primeira procura terminar: antes disso a tela não afirma que o jogo falta.</summary>
    public bool IsScanned { get; private set; }

    /// <summary>O jogo não foi encontrado, mas o menu Iniciar, onde ele poderia estar, não pôde ser lido.</summary>
    public bool StartMenuUnread { get; private set; }

    public bool IsFound => IsRunning || Install is not null || HasConfigFile;

    public bool IsMissing => IsScanned && !IsFound && !StartMenuUnread;

    /// <summary>A palavra ao lado do nome: vazia para um jogo instalado e fechado.</summary>
    public string StateText =>
        IsRunning ? (Game.RunsInEmulator ? "Emulador aberto" : "Aberto") :
        IsMissing ? "Não encontrado" :
        IsScanned && !IsFound ? "Menu Iniciar não lido" :
        string.Empty;

    /// <summary>O que um leitor de tela anuncia para o item.</summary>
    public string AutomationName => StateText.Length == 0 ? Name : $"{Name}, {StateText}";

    public void SetScan(GameInstall? install, bool hasConfigFile, bool startMenuUnread)
    {
        Install = install;
        HasConfigFile = hasConfigFile;
        StartMenuUnread = startMenuUnread;
        IsScanned = true;
        RaiseStateChanged();
    }

    /// <summary>Guarda os processos lidos agora. Devolve verdadeiro quando a lista mudou.</summary>
    public bool SetProcesses(IReadOnlyList<int> processIds)
    {
        if (ProcessIds.SequenceEqual(processIds)) return false;
        ProcessIds = processIds;
        RaiseStateChanged();
        return true;
    }

    private void RaiseStateChanged()
    {
        foreach (var property in new[] { nameof(IsRunning), nameof(IsFound), nameof(IsMissing), nameof(StateText), nameof(AutomationName) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
