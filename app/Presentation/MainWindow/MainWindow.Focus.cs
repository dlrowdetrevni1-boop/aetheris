using System.Windows;
using System.Windows.Input;

namespace DlrowOptimizer;

/// <summary>
/// Foco do teclado de um controle que se desliga enquanto trabalha. O WPF tira o foco de um
/// controle desligado e o entrega à janela; quem navega pelo teclado voltaria ao começo dela a
/// cada interruptor ou botão acionado. Aqui o foco volta ao controle quando ele fica disponível
/// de novo.
/// </summary>
public partial class MainWindow
{
    /// <summary>O controle que perdeu o foco ao ser desligado, enquanto o foco não foi para outro lugar.</summary>
    private UIElement? _focusOwnerWhileBusy;

    private void KeepFocusOnBusyControls() =>
        AddHandler(Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnKeyboardFocusLeft), handledEventsToo: true);

    private void OnKeyboardFocusLeft(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Qualquer troca de foco encerra a espera anterior: a pessoa escolheu outro lugar.
        ReleaseFocusOwner();
        // O foco só sai de um controle desligado pela mão do WPF.
        if (e.OldFocus is not UIElement { IsEnabled: false } busy) return;
        _focusOwnerWhileBusy = busy;
        busy.IsEnabledChanged += OnFocusOwnerEnabledChanged;
    }

    private void OnFocusOwnerEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not UIElement owner || !ReferenceEquals(owner, _focusOwnerWhileBusy) || e.NewValue is not true) return;
        ReleaseFocusOwner();
        // Só para quem está no teclado. Receber o foco traz o controle para a área visível, e quem
        // rolou a tela com o mouse enquanto esperava não deve vê-la pular de volta.
        if (owner.IsVisible && InputManager.Current.MostRecentInputDevice is KeyboardDevice) owner.Focus();
    }

    private void ReleaseFocusOwner()
    {
        if (_focusOwnerWhileBusy is not { } owner) return;
        owner.IsEnabledChanged -= OnFocusOwnerEnabledChanged;
        _focusOwnerWhileBusy = null;
    }
}
