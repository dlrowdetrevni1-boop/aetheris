using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace DlrowOptimizer;

public sealed class ParticleField : FrameworkElement
{
    private readonly Random _random = new(0xD1A0F);
    private readonly List<Dot> _dots = [];
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private Point _cursor = new(.5, .5), _smooth = new(.5, .5);
    private bool _running;
    private double _quality = 1;

    public ParticleField()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => { _running = true; Rebuild(); CompositionTarget.Rendering += RenderFrame; };
        Unloaded += (_, _) => { _running = false; CompositionTarget.Rendering -= RenderFrame; };
        SizeChanged += (_, _) => Rebuild();
    }

    public double Density { get => (double)GetValue(DensityProperty); set => SetValue(DensityProperty, value); }
    public static readonly DependencyProperty DensityProperty = P(nameof(Density), 20d);
    public double Coverage { get => (double)GetValue(CoverageProperty); set => SetValue(CoverageProperty, value); }
    public static readonly DependencyProperty CoverageProperty = P(nameof(Coverage), .8d);
    public double Jitter { get => (double)GetValue(JitterProperty); set => SetValue(JitterProperty, value); }
    public static readonly DependencyProperty JitterProperty = P(nameof(Jitter), .6d);
    public double DotSize { get => (double)GetValue(DotSizeProperty); set => SetValue(DotSizeProperty, value); }
    public static readonly DependencyProperty DotSizeProperty = P(nameof(DotSize), 1d);
    public double SizeVariation { get => (double)GetValue(SizeVariationProperty); set => SetValue(SizeVariationProperty, value); }
    public static readonly DependencyProperty SizeVariationProperty = P(nameof(SizeVariation), 1d);
    public double Falloff { get => (double)GetValue(FalloffProperty); set => SetValue(FalloffProperty, value); }
    public static readonly DependencyProperty FalloffProperty = P(nameof(Falloff), 1d);
    public double Layers { get => (double)GetValue(LayersProperty); set => SetValue(LayersProperty, value); }
    public static readonly DependencyProperty LayersProperty = P(nameof(Layers), 2d);
    public double LayerScale { get => (double)GetValue(LayerScaleProperty); set => SetValue(LayerScaleProperty, value); }
    public static readonly DependencyProperty LayerScaleProperty = P(nameof(LayerScale), 1.9d);
    public double LayerFade { get => (double)GetValue(LayerFadeProperty); set => SetValue(LayerFadeProperty, value); }
    public static readonly DependencyProperty LayerFadeProperty = P(nameof(LayerFade), .5d);
    public string ColorFrom { get => (string)GetValue(ColorFromProperty); set => SetValue(ColorFromProperty, value); }
    public static readonly DependencyProperty ColorFromProperty = P(nameof(ColorFrom), "#3A3A3D");
    public string ColorTo { get => (string)GetValue(ColorToProperty); set => SetValue(ColorToProperty, value); }
    public static readonly DependencyProperty ColorToProperty = P(nameof(ColorTo), "#8A8A90");
    public string BackgroundColor { get => (string)GetValue(BackgroundColorProperty); set => SetValue(BackgroundColorProperty, value); }
    public static readonly DependencyProperty BackgroundColorProperty = P(nameof(BackgroundColor), "Transparent");
    public double Twinkle { get => (double)GetValue(TwinkleProperty); set => SetValue(TwinkleProperty, value); }
    public static readonly DependencyProperty TwinkleProperty = P(nameof(Twinkle), .4d);
    public double TwinkleSpeed { get => (double)GetValue(TwinkleSpeedProperty); set => SetValue(TwinkleSpeedProperty, value); }
    public static readonly DependencyProperty TwinkleSpeedProperty = P(nameof(TwinkleSpeed), 1d);
    public double DriftSpeed { get => (double)GetValue(DriftSpeedProperty); set => SetValue(DriftSpeedProperty, value); }
    public static readonly DependencyProperty DriftSpeedProperty = P(nameof(DriftSpeed), .012d);
    public double DriftAngle { get => (double)GetValue(DriftAngleProperty); set => SetValue(DriftAngleProperty, value); }
    public static readonly DependencyProperty DriftAngleProperty = P(nameof(DriftAngle), 90d);
    public double Vignette { get => (double)GetValue(VignetteProperty); set => SetValue(VignetteProperty, value); }
    public static readonly DependencyProperty VignetteProperty = P(nameof(Vignette), 0d);
    public double Brightness { get => (double)GetValue(BrightnessProperty); set => SetValue(BrightnessProperty, value); }
    public static readonly DependencyProperty BrightnessProperty = P(nameof(Brightness), 1d);
    public double OpacityAmount { get => (double)GetValue(OpacityAmountProperty); set => SetValue(OpacityAmountProperty, value); }
    public static readonly DependencyProperty OpacityAmountProperty = P(nameof(OpacityAmount), 1d);
    public bool CursorInteraction { get => (bool)GetValue(CursorInteractionProperty); set => SetValue(CursorInteractionProperty, value); }
    public static readonly DependencyProperty CursorInteractionProperty = P(nameof(CursorInteraction), true);
    public double CursorParallax { get => (double)GetValue(CursorParallaxProperty); set => SetValue(CursorParallaxProperty, value); }
    public static readonly DependencyProperty CursorParallaxProperty = P(nameof(CursorParallax), .06d);
    public bool AdaptiveQuality { get => (bool)GetValue(AdaptiveQualityProperty); set => SetValue(AdaptiveQualityProperty, value); }
    public static readonly DependencyProperty AdaptiveQualityProperty = P(nameof(AdaptiveQuality), true);
    public double TargetFps { get => (double)GetValue(TargetFpsProperty); set => SetValue(TargetFpsProperty, value); }
    public static readonly DependencyProperty TargetFpsProperty = P(nameof(TargetFps), 60d);
    public double Dpr { get => (double)GetValue(DprProperty); set => SetValue(DprProperty, value); }
    public static readonly DependencyProperty DprProperty = P(nameof(Dpr), 2d);
    public bool Paused { get => (bool)GetValue(PausedProperty); set => SetValue(PausedProperty, value); }
    public static readonly DependencyProperty PausedProperty = P(nameof(Paused), false);

    public void SetCursorPosition(Point point) => _cursor = new(Math.Clamp(point.X / Math.Max(1, ActualWidth), 0, 1), Math.Clamp(point.Y / Math.Max(1, ActualHeight), 0, 1));
    public void ResetCursorPosition() => _cursor = new(.5, .5);

    private static DependencyProperty P(string name, object value) => DependencyProperty.Register(name, value.GetType(), typeof(ParticleField), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender, OnParameterChanged));
    private static void OnParameterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) { var f = (ParticleField)d; if (e.Property == DensityProperty || e.Property == CoverageProperty || e.Property == LayersProperty || e.Property == LayerScaleProperty) f.Rebuild(); }
    private void Rebuild()
    {
        if (ActualWidth < 2 || ActualHeight < 2) return;
        _dots.Clear(); var shortSide = Math.Min(ActualWidth, ActualHeight); var cols = Math.Max(2, (int)Density); var rows = Math.Max(2, (int)Math.Ceiling(cols * ActualHeight / shortSide));
        var layers = Math.Clamp((int)Math.Round(Layers), 1, 4);
        for (var layer = 0; layer < layers; layer++) { var scale = Math.Pow(Math.Max(1, LayerScale), layer); var cx = Math.Max(1, (int)(cols * scale)); var cy = Math.Max(1, (int)(rows * scale)); for (var y = 0; y < cy; y++) for (var x = 0; x < cx; x++) if (_random.NextDouble() <= Math.Clamp(Coverage, 0, 1)) _dots.Add(new((x + .5 + (_random.NextDouble() - .5) * Jitter) / cx, (y + .5 + (_random.NextDouble() - .5) * Jitter) / cy, _random.NextDouble(), layer, _random.NextDouble() * Math.PI * 2)); }
    }
    private void RenderFrame(object? sender, EventArgs e)
    {
        if (!_running || Paused) return;
        InvalidateVisual();
        if (AdaptiveQuality && RenderCapability.Tier < 0x20000) { _quality = .72; return; }
        _quality = Math.Min(1, _quality + .001);
    }
    protected override void OnRender(DrawingContext dc)
    {
        var bg = Parse(BackgroundColor, Colors.Transparent); if (bg.A > 0) dc.DrawRectangle(new SolidColorBrush(bg), null, new Rect(0, 0, ActualWidth, ActualHeight)); if (_dots.Count == 0) return;
        var now = _watch.Elapsed.TotalSeconds; _smooth = new(_smooth.X + (_cursor.X - _smooth.X) * .08, _smooth.Y + (_cursor.Y - _smooth.Y) * .08); var from = Parse(ColorFrom, Colors.Magenta); var to = Parse(ColorTo, Colors.White); var ang = DriftAngle * Math.PI / 180; var maxLayer = Math.Max(1, (int)Math.Round(Layers) - 1);
        foreach (var dot in _dots) { var depth = (double)dot.Layer / maxLayer; var px = CursorInteraction ? (_smooth.X - .5) * CursorParallax * (1 - depth) : 0; var py = CursorInteraction ? (_smooth.Y - .5) * CursorParallax * (1 - depth) : 0; var x = Mod(dot.X + Math.Cos(ang) * now * DriftSpeed * (1 - depth) + px); var y = Mod(dot.Y + Math.Sin(ang) * now * DriftSpeed * (1 - depth) + py); var v = Math.Clamp(.25 + dot.Random * .75 * SizeVariation, 0, 1); var alpha = Math.Clamp((1 - depth * LayerFade) * Brightness * (1 + Math.Sin(now * TwinkleSpeed * 4 + dot.Phase) * Twinkle * .25) * OpacityAmount, 0, 1); if (Vignette > 0) alpha *= 1 - Math.Clamp(Math.Sqrt((x - .5) * (x - .5) + (y - .5) * (y - .5)) * Vignette, 0, .9); var c = Mix(from, to, v); c.A = (byte)(c.A * alpha); var r = Math.Max(.25, (.35 + v * 1.4) * DotSize * _quality); dc.DrawEllipse(new SolidColorBrush(c), null, new Point(x * ActualWidth, y * ActualHeight), r, r); }
    }
    private static double Mod(double x) => x - Math.Floor(x);
    private static Color Parse(string s, Color fallback) { try { return (Color)ColorConverter.ConvertFromString(s); } catch { return fallback; } }
    private static Color Mix(Color a, Color b, double t) => Color.FromArgb((byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    private sealed record Dot(double X, double Y, double Random, int Layer, double Phase);
}
