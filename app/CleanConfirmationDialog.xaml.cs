using System.Windows;
using System.Windows.Input;

namespace DlrowOptimizer;

public partial class CleanConfirmationDialog : Window
{
    public bool Confirmed { get; private set; }
    /// <summary>
    /// Pede uma confirmação. <paramref name="confirmLabel"/> é o verbo da ação que está sendo
    /// confirmada ("Desinstalar", "Remover"), para o botão dizer o que acontece ao ser acionado.
    /// </summary>
    public static bool Confirm(Window owner, string title, string message, string confirmLabel = "Continuar")
    {
        var dialog = new CleanConfirmationDialog(title, message, confirmLabel) { Owner = owner };
        using ((owner as IModalHost)?.DimForDialog())
        {
            dialog.ShowDialog();
        }
        return dialog.Confirmed;
    }
    public CleanConfirmationDialog(string title, string message, string confirmLabel = "Continuar")
    {
        InitializeComponent();
        // A janela não tem barra de título, mas o título é o nome que um leitor de tela anuncia.
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmLabel;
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
