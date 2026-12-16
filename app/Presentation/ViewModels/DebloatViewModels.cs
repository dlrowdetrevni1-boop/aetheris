using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>Linha de uma das listas do Debloat. O que muda depois de lida avisa a tela.</summary>
public abstract class DebloatItemBase : INotifyPropertyChanged
{
    private bool _isSelected;

    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    /// <summary>Texto em que o filtro da lista procura, já sem acentos e em minúsculas.</summary>
    public string SearchKey => SearchText.Fold(SearchSource);

    protected virtual string SearchSource => $"{Name} {Detail} {Status}";

    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged(string? propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class DebloatAppItem : DebloatItemBase
{
    public string Publisher { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string InstallLocation { get; init; } = string.Empty;
    public string UninstallCommand { get; init; } = string.Empty;
    public bool IsWindowsPackage { get; init; }
    public bool CanUninstall { get; init; }

    /// <summary>Aviso curto ao lado do nome quando remover o item tem um efeito colateral.</summary>
    public string Caution { get; init; } = string.Empty;
    public RegistryHive UninstallRegistryHive { get; init; } = RegistryHive.CurrentUser;
    public RegistryView UninstallRegistryView { get; init; } = RegistryView.Default;
    public string UninstallRegistrySubKey { get; init; } = string.Empty;

    protected override string SearchSource => $"{Name} {Publisher} {Version}";
}

public sealed class StartupItem : DebloatItemBase
{
    private bool _enabled;

    public string Command { get; init; } = string.Empty;

    /// <summary>De onde o Windows lê a entrada, em palavras de quem usa: "Seu usuário", "Pasta Inicializar".</summary>
    public string Location { get; init; } = string.Empty;
    public bool RequiresAdministrator { get; init; }
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (SetField(ref _enabled, value)) OnPropertyChanged(nameof(StateLabel));
        }
    }

    public string StateLabel => Enabled ? "Ativado" : "Desativado";

    protected override string SearchSource => $"{Name} {Command} {Location}";
}

public sealed class WindowsServiceItem : DebloatItemBase
{
    private string _startupType = string.Empty;
    private bool _enabled;

    public string ServiceName { get; init; } = string.Empty;

    /// <summary>Estado informado pelo Win32_Service: Running, Stopped, Paused e os estados de transição.</summary>
    public string ServiceState { get; init; } = string.Empty;
    public bool CanManage { get; init; }
    public bool RequiresAdministrator { get; init; }

    /// <summary>Tipo de inicialização no vocabulário do Win32_Service: Auto, Manual, Disabled, Boot ou System.</summary>
    public string StartupType
    {
        get => _startupType;
        set
        {
            if (SetField(ref _startupType, value)) OnPropertyChanged(nameof(StartupLabel));
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set => SetField(ref _enabled, value);
    }

    public string StartupLabel => StartupType.ToLowerInvariant() switch
    {
        "auto" => "Automático",
        "manual" => "Manual",
        "disabled" => "Desativado",
        "boot" or "system" => "Sistema",
        _ => StartupType
    };

    public string StateLabel => ServiceState.ToLowerInvariant() switch
    {
        "running" => "Em execução",
        "stopped" => "Parado",
        "paused" => "Pausado",
        "start pending" => "Iniciando",
        "stop pending" => "Parando",
        "continue pending" => "Retomando",
        "pause pending" => "Pausando",
        _ => ServiceState
    };

    public string ProtectionLabel => CanManage ? string.Empty : "Protegido";

    public string? ProtectionHint => CanManage ? null : "Serviço essencial do Windows. O Aetheris não deixa desativar.";

    protected override string SearchSource => $"{Name} {ServiceName} {StateLabel} {StartupLabel} {ProtectionLabel}";
}
