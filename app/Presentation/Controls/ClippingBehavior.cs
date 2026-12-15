using System.Windows;
using System.Windows.Media;

namespace DlrowOptimizer;

/// <summary>
/// Aplica clipping arredondado real a qualquer <see cref="FrameworkElement"/>.
/// <para>O clipping é atualizado em SizeChanged; isso evita vazamento de efeitos
/// animados sem alterar cores, espaçamentos ou estados visuais.</para>
/// </summary>
public static class ClippingBehavior
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.RegisterAttached(
        "CornerRadius",
        typeof(double),
        typeof(ClippingBehavior),
        new FrameworkPropertyMetadata(0d, OnCornerRadiusChanged));

    public static void SetCornerRadius(DependencyObject element, double value) => element.SetValue(CornerRadiusProperty, value);
    public static double GetCornerRadius(DependencyObject element) => (double)element.GetValue(CornerRadiusProperty);

    private static void OnCornerRadiusChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args)
    {
        if (dependencyObject is not FrameworkElement element) return;
        element.SizeChanged -= Element_SizeChanged;
        if ((double)args.NewValue <= 0)
        {
            element.Clip = null;
            return;
        }
        element.SizeChanged += Element_SizeChanged;
        UpdateClip(element);
    }

    private static void Element_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateClip((FrameworkElement)sender);

    private static void UpdateClip(FrameworkElement element)
    {
        var radius = Math.Max(0, Math.Min(GetCornerRadius(element), Math.Min(element.ActualWidth, element.ActualHeight) / 2));
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0 || radius <= 0) return;
        element.Clip = new RectangleGeometry(new Rect(0, 0, element.ActualWidth, element.ActualHeight), radius, radius);
    }
}
