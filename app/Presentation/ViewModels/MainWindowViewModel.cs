using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DlrowOptimizer.Presentation.ViewModels;

public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private string _currentPage = "HomePage";
    private string _statusText = "Painel local";
    private bool _isBusy;
    private bool _sidebarExpanded;
    private double _operationProgress;
    private string _operationTitle = string.Empty;
    private string _operationDetail = string.Empty;

    public string CurrentPage { get => _currentPage; set => Set(ref _currentPage, value); }
    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public bool IsBusy { get => _isBusy; set => Set(ref _isBusy, value); }
    public bool SidebarExpanded { get => _sidebarExpanded; set => Set(ref _sidebarExpanded, value); }
    public double OperationProgress { get => _operationProgress; set => Set(ref _operationProgress, value); }
    public string OperationTitle { get => _operationTitle; set => Set(ref _operationTitle, value); }
    public string OperationDetail { get => _operationDetail; set => Set(ref _operationDetail, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}