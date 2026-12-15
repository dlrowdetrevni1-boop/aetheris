using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Win32;

namespace DlrowOptimizer;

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

    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }
}

public sealed class DebloatAppItem : DebloatItemBase
{
    public string Publisher { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string InstallLocation { get; init; } = string.Empty;
    public string UninstallCommand { get; init; } = string.Empty;
    public bool IsWindowsPackage { get; init; }
    public bool CanUninstall { get; init; }
    public RegistryHive UninstallRegistryHive { get; init; } = RegistryHive.CurrentUser;
    public RegistryView UninstallRegistryView { get; init; } = RegistryView.Default;
    public string UninstallRegistrySubKey { get; init; } = string.Empty;
    public string SourceLabel => IsWindowsPackage ? "Pacote Windows" : "Aplicativo instalado";
}

public sealed class StartupItem : DebloatItemBase
{
    public string Command { get; init; } = string.Empty;
    public string Location { get; init; } = string.Empty;
    public bool Enabled { get; set; }
    public bool RequiresAdministrator { get; init; }
}

public sealed class WindowsServiceItem : DebloatItemBase
{
    public string ServiceName { get; init; } = string.Empty;
    public string StartupType { get; set; } = string.Empty;
    public string ServiceState { get; init; } = string.Empty;
    public bool Enabled { get; set; }
    public bool CanManage { get; init; }
    public bool RequiresAdministrator { get; init; }
}
