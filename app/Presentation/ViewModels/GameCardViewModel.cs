using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DlrowOptimizer;

public sealed class GameCardViewModel : INotifyPropertyChanged
{
    public GameDefinition Definition { get; }
    public string Name => Definition.Name;
    public string Genre => Definition.Genre;
    public string Id => Definition.Id;
    public string Developer => Definition.Developer;
    public string ReleaseDate => Definition.ReleaseDate;
    public string Synopsis => Definition.Synopsis;
    public string PosterUrl => Definition.PosterUrl;
    public IReadOnlyList<GameLauncherDefinition> Launchers => Definition.Launchers ?? Array.Empty<GameLauncherDefinition>();

    private bool _running;
    private int _processCount;
    private bool _isSelected;
    private bool _isInstalled;
    private bool _isFavorite;
    private string _selectedLauncherId;
    private string _status = "FECHADO · abra o jogo para configurar";

    // Hardware / CPU toggles from Image 4
    private bool _disableCpu0 = false;
    private bool _disableECores = false;
    private bool _disableSmt = false;
    private string _selectedGraphicsPreset = "Performance";
    private int _modifiedProcessCount = 0;
    private int _pendingActionsCount = 0;

    public bool Running 
    { 
        get => _running; 
        private set 
        { 
            if (_running == value) return; 
            _running = value; 
            OnPropertyChanged(); 
            OnPropertyChanged(nameof(CanConfigure)); 
            OnPropertyChanged(nameof(CardOpacity)); 
            OnPropertyChanged(nameof(BadgeText)); 
            OnPropertyChanged(nameof(BadgeBackground)); 
            OnPropertyChanged(nameof(BadgeForeground)); 
        } 
    }

    public int ProcessCount 
    { 
        get => _processCount; 
        private set { if (_processCount == value) return; _processCount = value; OnPropertyChanged(); } 
    }

    public bool CanConfigure => Running || IsInstalled;

    public bool IsSelected 
    { 
        get => _isSelected; 
        set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); } 
    }

    public bool IsInstalled 
    { 
        get => _isInstalled; 
        set { if (_isInstalled == value) return; _isInstalled = value; OnPropertyChanged(); OnPropertyChanged(nameof(InstalledBadgeText)); } 
    }

    public bool IsFavorite 
    { 
        get => _isFavorite; 
        set { if (_isFavorite == value) return; _isFavorite = value; OnPropertyChanged(); } 
    }

    public string SelectedLauncherId 
    { 
        get => _selectedLauncherId; 
        set { if (_selectedLauncherId == value) return; _selectedLauncherId = value; OnPropertyChanged(); OnPropertyChanged(nameof(SelectedLauncherName)); } 
    }

    public string SelectedLauncherName => Launchers.FirstOrDefault(l => l.Id == SelectedLauncherId)?.Name ?? Launchers.FirstOrDefault()?.Name ?? "Padrão";

    public bool DisableCpu0 
    { 
        get => _disableCpu0; 
        set { if (_disableCpu0 == value) return; _disableCpu0 = value; OnPropertyChanged(); } 
    }

    public bool DisableECores 
    { 
        get => _disableECores; 
        set { if (_disableECores == value) return; _disableECores = value; OnPropertyChanged(); } 
    }

    public bool DisableSmt 
    { 
        get => _disableSmt; 
        set { if (_disableSmt == value) return; _disableSmt = value; OnPropertyChanged(); } 
    }

    public string SelectedGraphicsPreset 
    { 
        get => _selectedGraphicsPreset; 
        set { if (_selectedGraphicsPreset == value) return; _selectedGraphicsPreset = value; OnPropertyChanged(); } 
    }

    public int ModifiedProcessCount 
    { 
        get => _modifiedProcessCount; 
        set { var safeValue = Math.Max(0, value); if (_modifiedProcessCount == safeValue) return; _modifiedProcessCount = safeValue; OnPropertyChanged(); } 
    }

    public int PendingActionsCount 
    { 
        get => _pendingActionsCount; 
        set { if (_pendingActionsCount == value) return; _pendingActionsCount = value; OnPropertyChanged(); } 
    }

    public double CardOpacity => Running ? 1.0 : (IsInstalled ? 0.95 : 0.65);
    public string StatusText { get => _status; private set { if (_status == value) return; _status = value; OnPropertyChanged(); } }
    
    public string BadgeText => Running ? "EM EXECUÇÃO" : (IsInstalled ? "INSTALADO" : "NÃO INSTALADO");
    public string BadgeBackground => Running ? "#747982" : (IsInstalled ? "#E5E7EB" : "#F4F5F7");
    public string BadgeForeground => Running ? "#FFFFFF" : "#454951";

    public string InstalledBadgeText => IsInstalled ? "Instalados" : "Instalar";

    public GameCardViewModel(GameDefinition definition)
    {
        Definition = definition;
        _isInstalled = false;
        _selectedLauncherId = definition.Launchers?.FirstOrDefault(l => l.IsPrimary)?.Id ?? definition.Launchers?.FirstOrDefault()?.Id ?? "Default";
    }

    public void Update(GameRuntimeState state)
    {
        Running = state.Running;
        ProcessCount = state.ProcessCount;
        StatusText = state.Status;
        IsInstalled = state.Installed;
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(BadgeBackground));
        OnPropertyChanged(nameof(BadgeForeground));
        OnPropertyChanged(nameof(CardOpacity));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

