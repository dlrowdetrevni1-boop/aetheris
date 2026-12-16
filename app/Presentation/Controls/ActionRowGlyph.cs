using System.Windows;

namespace DlrowOptimizer;

/// <summary>
/// Ícone à direita de uma linha de ação. A seta para a direita leva a outra tela do Aetheris;
/// a seta em diagonal avisa que a linha abre algo do Windows, fora do aplicativo.
/// </summary>
public static class ActionRowGlyph
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(string), typeof(ActionRowGlyph), new FrameworkPropertyMetadata("ChevronRight"));

    public static string GetIcon(DependencyObject element) => (string)element.GetValue(IconProperty);

    public static void SetIcon(DependencyObject element, string value) => element.SetValue(IconProperty, value);
}
