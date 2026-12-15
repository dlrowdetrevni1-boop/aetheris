using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DlrowOptimizer;

public partial class CleanConfirmationDialog : Window
{
    public bool Confirmed { get; private set; }
    public static bool Confirm(Window owner, string title, string message)
    {
        var dialog = new CleanConfirmationDialog(title, message) { Owner = owner };
        dialog.ShowDialog();
        return dialog.Confirmed;
    }
    public CleanConfirmationDialog(string title, string message)
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) { Confirmed = false; DialogResult = false; Close(); }
    private void Confirm_Click(object sender, RoutedEventArgs e) { Confirmed = true; DialogResult = true; Close(); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Confirmed = false; DialogResult = false; Close(); }
        else if (e.Key == Key.Enter) { Confirmed = true; DialogResult = true; Close(); }
        base.OnKeyDown(e);
    }
}
