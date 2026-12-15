using System.Linq;
using System.Windows;

namespace DlrowOptimizer;

public partial class GameHardwareDialog : Window
{
    private readonly GameCardViewModel _card;

    public GameHardwareDialog(GameCardViewModel card)
    {
        InitializeComponent();
        _card = card;
        DialogTitleText.Text = $"Configurações de Hardware & CPU - {card.Name}";
        DisableCpu0CheckBox.IsChecked = false;
        DisableECoresCheckBox.IsChecked = false;
        DisableSmtCheckBox.IsChecked = false;

        // Afinidade desativada: a topologia lÃ³gica/fÃ­sica e processor groups ainda nÃ£o sÃ£o enumerados com seguranÃ§a.
        int cores = Environment.ProcessorCount;
        if (cores < 8)
        {
            ECoresBadgeText.Text = "Unsupported";
        }

        Owner = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
    }

    public static bool ShowDialog(GameCardViewModel card)
    {
        var dlg = new GameHardwareDialog(card);
        return dlg.ShowDialog() == true;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        // Nenhuma afinidade e alterada enquanto o mapeamento de topologia nao estiver validado.
        DialogResult = true;
    }
    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
