using System;
using System.Windows;
using System.Windows.Controls;

namespace DlrowOptimizer.Presentation.Views;

public partial class BiosView : UserControl
{
    public event EventHandler? OpenUefiSettingsRequested;

    public BiosView()
    {
        InitializeComponent();
    }

    private void OpenRecovery_Click(object sender, RoutedEventArgs e)
    {
        OpenUefiSettingsRequested?.Invoke(this, EventArgs.Empty);
    }
}