using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DlrowOptimizer;

public partial class PostInstallDialog : Window
{
    private readonly List<TextBlock> _statusTexts = new();
    private bool _executionStarted;

    public event Func<Task>? StartRequested;

    public PostInstallDialog(IReadOnlyList<string> steps)
    {
        InitializeComponent();
        foreach (var step in steps)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new TextBlock { Text = step, FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(35, 35, 35)) };
            var status = new TextBlock { Text = "Aguardando", FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(119, 119, 119)) };
            Grid.SetColumn(status, 1);
            row.Children.Add(name);
            row.Children.Add(status);
            StepsPanel.Children.Add(row);
            _statusTexts.Add(status);
        }
    }

    public void SetRunning(int index)
    {
        _statusTexts[index].Text = "Aplicando...";
        _statusTexts[index].Foreground = new SolidColorBrush(Color.FromRgb(35, 35, 35));
        TitleText.Text = "Aplicando alterações";
        DescriptionText.Text = "A aplicação está em execução. Você pode fechar esta janela se precisar.";
        ProgressBar.Visibility = Visibility.Visible;
        ProgressBar.IsIndeterminate = true;
        CancelButton.IsEnabled = false;
    }

    public void SetResult(int index, bool success)
    {
        _statusTexts[index].Text = success ? "Concluída" : "Não concluída";
        _statusTexts[index].Foreground = new SolidColorBrush(success ? Color.FromRgb(43, 154, 103) : Color.FromRgb(194, 84, 84));
    }

    public void Complete(bool success)
    {
        ProgressBar.IsIndeterminate = false;
        ProgressBar.Visibility = Visibility.Collapsed;
        TitleText.Text = success ? "Aplicação concluída" : "Aplicação não concluída";
        DescriptionText.Text = success
            ? "As etapas selecionadas foram concluídas."
            : "Uma ou mais etapas não puderam ser concluídas. Consulte os estados acima.";
        SummaryText.Text = success ? "Você pode fechar esta janela." : "Corrija o requisito indicado e tente novamente.";
        ConfirmButton.Visibility = Visibility.Collapsed;
        CancelButton.Content = "Fechar";
        CancelButton.IsEnabled = true;
        _executionStarted = true;
    }

    private async void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        if (_executionStarted) return;
        _executionStarted = true;
        ConfirmButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        var handler = StartRequested;
        if (handler is not null)
        {
            await handler();
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_executionStarted) DialogResult = false;
        else Close();
    }
}
