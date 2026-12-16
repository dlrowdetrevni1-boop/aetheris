using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace DlrowOptimizer;

/// <summary>
/// Linha de opção sem caixa: o conteúdo fica direto sobre o fundo da tela, com
/// um fio embaixo e uma lavagem discreta quando o ponteiro passa.
///
/// Clicar em qualquer ponto da linha aciona o interruptor ou a caixa de seleção que ela
/// contém, como um clique no próprio controle: o estado muda e o evento Click é disparado.
/// A linha não recebe foco de teclado: quem recebe é o controle, para o Tab não parar duas
/// vezes no mesmo ajuste. O visual está no estilo implícito de App.xaml.
/// </summary>
public sealed class OptionRow : ContentControl
{
    private bool _pressed;

    static OptionRow()
    {
        FocusableProperty.OverrideMetadata(typeof(OptionRow), new FrameworkPropertyMetadata(false));
        KeyboardNavigation.IsTabStopProperty.OverrideMetadata(typeof(OptionRow), new FrameworkPropertyMetadata(false));
    }

    // Um controle dentro da linha (o interruptor, uma caixa de seleção) trata o próprio
    // clique e marca o evento como tratado; nesse caso estes métodos nem são chamados.
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _pressed = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _pressed = false;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var clicked = _pressed;
        _pressed = false;
        if (!clicked || FindToggle(this) is not { IsEnabled: true } toggle) return;
        toggle.IsChecked = toggle.IsChecked != true;
        // Mesma ordem de um clique real: primeiro o estado, depois o Click.
        toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, toggle));
        e.Handled = true;
    }

    private static ToggleButton? FindToggle(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is ToggleButton toggle) return toggle;
            if (FindToggle(child) is { } nested) return nested;
        }
        return null;
    }
}
