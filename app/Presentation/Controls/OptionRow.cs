using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DlrowOptimizer;

/// <summary>
/// Linha de opção sem caixa: o conteúdo fica direto sobre o fundo da tela, com
/// um fio embaixo e uma lavagem discreta quando o ponteiro passa.
///
/// A linha não recebe foco de teclado. Quem recebe é o controle que ela contém
/// (um interruptor, um botão), para o Tab não parar duas vezes no mesmo ajuste.
/// O visual está no estilo implícito definido em App.xaml.
/// </summary>
public sealed class OptionRow : ContentControl
{
    static OptionRow()
    {
        FocusableProperty.OverrideMetadata(typeof(OptionRow), new FrameworkPropertyMetadata(false));
        KeyboardNavigation.IsTabStopProperty.OverrideMetadata(typeof(OptionRow), new FrameworkPropertyMetadata(false));
    }
}
