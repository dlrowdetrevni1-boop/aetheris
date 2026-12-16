using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DlrowOptimizer;

/// <summary>
/// Confirma as etapas da pós-formatação e depois mostra o andamento e o resultado de cada uma
/// na mesma lista. Enquanto as etapas rodam a janela não fecha: fechar deixaria o Windows
/// sendo alterado sem nada na tela.
/// </summary>
public partial class PostInstallDialog : Window
{
    private sealed record StepRow(TextBlock Status, TextBlock Note)
    {
        public bool Finished { get; set; }

        public bool Succeeded { get; set; }
    }

    private readonly List<StepRow> _rows = new();

    private bool _running;

    private bool _started;

    /// <summary>Disparado uma vez, quando a pessoa confirma. Quem assina roda as etapas e chama <see cref="Complete"/>.</summary>
    public event Func<Task>? StartRequested;

    public PostInstallDialog(IReadOnlyList<string> steps)
    {
        InitializeComponent();
        var title = (Style)FindResource("RowTitle");
        var detail = (Style)FindResource("RowDetail");
        var state = (Style)FindResource("RowState");
        foreach (var step in steps)
        {
            var note = new TextBlock { Style = detail, Visibility = Visibility.Collapsed };
            var text = new StackPanel { Margin = new Thickness(0, 0, 20, 0) };
            text.Children.Add(new TextBlock { Text = step, Style = title });
            text.Children.Add(note);

            var status = new TextBlock { Text = "Na fila", Style = state, Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumn(status, 1);

            var row = new Grid { Margin = new Thickness(0, 8, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(text);
            row.Children.Add(status);
            StepsPanel.Children.Add(row);
            _rows.Add(new StepRow(status, note));
        }

        ProgressBar.Maximum = steps.Count;
    }

    public void SetRunning(int index)
    {
        var row = _rows[index];
        row.Status.Text = "Aplicando";
        row.Status.Foreground = (Brush)FindResource("ThemeTextStrong");
    }

    /// <summary>Andamento dentro de uma etapa longa. Ignorado depois que a etapa já tem resultado.</summary>
    public void SetNote(int index, string text)
    {
        var row = _rows[index];
        if (row.Finished) return;
        row.Note.Text = text;
        row.Note.Visibility = Visibility.Visible;
    }

    public void SetResult(int index, PostInstallStepResult result)
    {
        var row = _rows[index];
        row.Finished = true;
        row.Succeeded = result.Success;
        row.Status.Text = result.Success ? "Concluída" : "Não concluída";
        row.Status.Foreground = (Brush)FindResource(result.Success ? "SuccessBrush" : "WarningBrush");
        row.Note.Text = result.Note ?? string.Empty;
        row.Note.Visibility = string.IsNullOrWhiteSpace(result.Note) ? Visibility.Collapsed : Visibility.Visible;
        ProgressBar.Value = _rows.Count(candidate => candidate.Finished);
    }

    public void Complete(int done, int total)
    {
        _running = false;
        ProgressBar.Visibility = Visibility.Collapsed;
        TitleText.Text = done == total
            ? "Etapas concluídas"
            : $"{done} de {total} etapas concluídas";
        DescriptionText.Text = done == total
            ? "O que pede reinício passa a valer depois de reiniciar o computador."
            : "Cada etapa abaixo diz o que aconteceu. As que não foram concluídas podem ser aplicadas de novo.";
        CancelButton.Content = "Fechar";
        CancelButton.Visibility = Visibility.Visible;
        CancelButton.IsDefault = true;
        CancelButton.Focus();
    }

    private async void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        if (_started) return;
        _started = true;
        _running = true;
        TitleText.Text = "Aplicando as etapas";
        DescriptionText.Text = "Mantenha o Aetheris aberto até a última terminar.";
        ConfirmButton.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Collapsed;
        ProgressBar.Value = 0;
        ProgressBar.Visibility = Visibility.Visible;

        if (StartRequested is { } start) await start();
        // Quem assina chama Complete; isto cobre uma assinatura que saiu antes disso.
        if (_running) Complete(_rows.Count(row => row.Succeeded), _rows.Count);
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        // Alt+F4 e Esc não interrompem as etapas; a janela fecha pelo botão quando elas acabam.
        if (_running) e.Cancel = true;
        base.OnClosing(e);
    }
}
