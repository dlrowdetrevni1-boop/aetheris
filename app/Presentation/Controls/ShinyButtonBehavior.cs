using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DlrowOptimizer;

internal static class ShinyButtonBehavior
{
    private static readonly DependencyProperty AttachedProperty = DependencyProperty.RegisterAttached("Attached", typeof(bool), typeof(ShinyButtonBehavior), new PropertyMetadata(false));

    public static void AttachToVisualTree(DependencyObject root)
    {
        foreach (var button in FindButtons(root)) Attach(button);
    }

    private static IEnumerable<ButtonBase> FindButtons(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ButtonBase button) yield return button;
            foreach (var nested in FindButtons(child)) yield return nested;
        }
    }

    private static void Attach(ButtonBase button)
    {
        if (GetAttached(button)) return;
        SetAttached(button, true);
        button.RenderTransformOrigin = new Point(.5, .5);
        button.MouseEnter += Button_MouseEnter;
        button.MouseLeave += Button_MouseLeave;
        button.PreviewMouseLeftButtonDown += Button_MouseDown;
        button.PreviewMouseLeftButtonUp += Button_MouseUp;
    }

    private static bool GetAttached(DependencyObject target) => (bool)target.GetValue(AttachedProperty);
    private static void SetAttached(DependencyObject target, bool value) => target.SetValue(AttachedProperty, value);

    private static void Button_MouseEnter(object sender, MouseEventArgs e) => AnimateScale((ButtonBase)sender, 1.035, 150);
    private static void Button_MouseLeave(object sender, MouseEventArgs e) => AnimateScale((ButtonBase)sender, 1, 120);
    private static void Button_MouseDown(object sender, MouseButtonEventArgs e) => AnimateScale((ButtonBase)sender, .975, 70);
    private static void Button_MouseUp(object sender, MouseButtonEventArgs e) => AnimateScale((ButtonBase)sender, ((ButtonBase)sender).IsMouseOver ? 1.035 : 1, 100);

    private static void AnimateScale(ButtonBase button, double value, int milliseconds)
    {
        if (!button.IsEnabled) return;
        if (button.RenderTransform is not ScaleTransform scale)
        {
            scale = new ScaleTransform(1, 1);
            button.RenderTransform = scale;
        }
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(value, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = easing });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(value, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = easing });
    }
}
