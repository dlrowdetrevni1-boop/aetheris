using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Threading;

namespace DlrowOptimizer;

/// <summary>Item exibido na pilha de avisos. As propriedades são as ligações usadas pelo DataTemplate do ToastHost.</summary>
public sealed class ToastItem
{
    public string Message { get; init; } = string.Empty;

    /// <summary>Glifo curto mostrado no círculo à esquerda.</summary>
    public string Icon { get; init; } = "i";

    /// <summary>Cor do círculo e da faixa lateral.</summary>
    public Brush Accent { get; init; } = Brushes.Gray;
}

/// <summary>
/// Fila de avisos não bloqueantes. A coleção é ligada diretamente ao ItemsControl,
/// então toda mutação precisa ocorrer na thread de UI — o encaminhamento pelo
/// <see cref="Dispatcher"/> é feito aqui para que os chamadores possam usar
/// <c>Show</c> de dentro de continuações assíncronas sem se preocupar.
/// </summary>
public sealed class ToastManager
{
    private const int MaximoVisivel = 4;
    private static readonly TimeSpan Duracao = TimeSpan.FromSeconds(6);

    private readonly Dispatcher _dispatcher;

    public ToastManager()
    {
        _dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
    }

    /// <summary>Coleção observável consumida pelo ToastHost.</summary>
    public ObservableCollection<ToastItem> Items { get; } = new();

    /// <summary>Enfileira um aviso. <paramref name="isWarning"/> troca a cor e o glifo.</summary>
    public void Show(string message, bool isWarning = false)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (!UserPreferencesStore.Current.ShowNotifications) return;

        var item = new ToastItem
        {
            Message = message.Trim(),
            Icon = isWarning ? "!" : "✓",
            Accent = isWarning
                ? new SolidColorBrush(Color.FromRgb(0xE8, 0xC1, 0x77))
                : new SolidColorBrush(Color.FromRgb(0x79, 0xD9, 0xAD))
        };

        if (_dispatcher.CheckAccess()) Enqueue(item);
        else _dispatcher.BeginInvoke(() => Enqueue(item));
    }

    /// <summary>Remove todos os avisos visíveis.</summary>
    public void Clear()
    {
        if (_dispatcher.CheckAccess()) Items.Clear();
        else _dispatcher.BeginInvoke(() => Items.Clear());
    }

    private void Enqueue(ToastItem item)
    {
        Items.Insert(0, item);
        while (Items.Count > MaximoVisivel) Items.RemoveAt(Items.Count - 1);

        var timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = Duracao };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Items.Remove(item);
        };
        timer.Start();
    }
}
