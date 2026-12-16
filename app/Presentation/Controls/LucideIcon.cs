using System.Windows;
using System.Windows.Media;

namespace DlrowOptimizer;

/// <summary>
/// Ícone vetorial no estilo Lucide, desenhado direto no <see cref="DrawingContext"/>.
///
/// Por que não usar imagem: em 100%, 125% e 150% de DPI um PNG fica borrado; a
/// geometria é traçada no tamanho final e sai nítida em qualquer escala.
///
/// As geometrias são desenhadas num quadro de 24×24 (o mesmo do Lucide) e escaladas
/// para o tamanho do controle. Cada geometria é parseada uma única vez e congelada
/// (<see cref="Freezable.Freeze"/>), então instâncias diferentes do mesmo ícone
/// compartilham o objeto sem custo e sem risco entre threads.
/// </summary>
public sealed class LucideIcon : FrameworkElement
{
    private const double Quadro = 24.0;

    private static readonly Dictionary<string, Geometry> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object CacheGate = new();

    /// <summary>Traçados de cada ícone, em coordenadas de 24×24.</summary>
    private static readonly IReadOnlyDictionary<string, string> Tracados = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Search"] = "M11 19a8 8 0 1 0 0-16 8 8 0 0 0 0 16Z M21 21l-4.3-4.3",
        ["HardDrive"] = "M22 12H2 M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11Z M6 16h.01 M10 16h.01",
        ["ChevronRight"] = "m9 18 6-6-6-6",
        ["ArrowUpRight"] = "M7 7h10v10 M7 17 17 7",
        ["ChevronLeft"] = "m15 18-6-6 6-6",
        ["ChevronDown"] = "m6 9 6 6 6-6",
        ["RefreshCw"] = "M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8 M21 3v5h-5 M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16 M8 16H3v5",
        ["Star"] = "M12 2l3.09 6.26L22 9.27l-5 4.87 1.18 6.88L12 17.77l-6.18 3.25L7 14.14 2 9.27l6.91-1.01Z",
        ["Mouse"] = "M12 2a7 7 0 0 1 7 7v6a7 7 0 0 1-14 0V9a7 7 0 0 1 7-7Z M12 6v4",
        ["X"] = "M18 6 6 18 M6 6l12 12",
        ["ArrowLeft"] = "m12 19-7-7 7-7 M19 12H5",
        ["Power"] = "M12 2v10 M18.4 6.6a9 9 0 1 1-12.77.04",
        ["Droplet"] = "M12 22a7 7 0 0 0 7-7c0-2-1-3.9-3-5.5s-3.5-4-4-6.5c-.5 2.5-2 4.9-4 6.5C6 11.1 5 13 5 15a7 7 0 0 0 7 7Z",
        ["Lock"] = "M5 11h14v10H5Z M7 11V7a5 5 0 0 1 10 0v4",
        ["Layers"] = "m12 2 10 5-10 5L2 7Z M2 17l10 5 10-5 M2 12l10 5 10-5",
        ["Check"] = "M20 6 9 17l-5-5",
        ["AlertTriangle"] = "m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3Z M12 9v4 M12 17h.01",
        ["RotateCcw"] = "M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8 M3 3v5h5",
        ["Home"] = "M3 9.5 12 3l9 6.5V20a1 1 0 0 1-1 1h-5v-7h-6v7H4a1 1 0 0 1-1-1Z",
        ["Gamepad2"] = "M6 11h4 M8 9v4 M15 12h.01 M18 10h.01 M17.32 5H6.68a4 4 0 0 0-3.98 3.59C2.6 9.42 2 14.46 2 16a3 3 0 0 0 3 3c1 0 1.5-.5 2-1l1.41-1.41A2 2 0 0 1 9.83 16h4.34a2 2 0 0 1 1.41.59L17 18c.5.5 1 1 2 1a3 3 0 0 0 3-3c0-1.54-.6-6.58-.69-7.26A4 4 0 0 0 17.32 5Z",
        ["Sliders"] = "M4 21v-7 M4 10V3 M12 21v-9 M12 8V3 M20 21v-5 M20 12V3 M1 14h6 M9 8h6 M17 16h6",
        ["LayoutGrid"] = "M3 3h7v7H3Z M14 3h7v7h-7Z M14 14h7v7h-7Z M3 14h7v7H3Z",
        ["Monitor"] = "M3 3h18v13H3Z M8 21h8 M12 16v5",
        ["Wifi"] = "M5 12.55a11 11 0 0 1 14.08 0 M1.42 9a16 16 0 0 1 21.16 0 M8.53 16.11a6 6 0 0 1 6.95 0 M12 20h.01",
        ["Wrench"] = "M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76Z",
        ["Activity"] = "M22 12h-4l-3 9L9 3l-3 9H2",
        ["MemoryStick"] = "M6 19v-3 M10 19v-3 M14 19v-3 M18 19v-3 M8 11V9 M16 11V9 M12 11V9 M2 15h20 M2 7a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v1.1a2 2 0 0 0 0 3.84V17a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2v-5.06a2 2 0 0 0 0-3.84Z",
        ["Cpu"] = "M9 9h6v6H9Z M4 4h16v16H4Z M9 1v3 M15 1v3 M9 20v3 M15 20v3 M20 9h3 M20 14h3 M1 9h3 M1 14h3",
        ["Trash2"] = "M3 6h18 M19 6l-1 14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 6 M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2 M10 11v6 M14 11v6",
        ["Zap"] = "M13 2 3 14h8l-1 8 10-12h-8Z",
        ["Shield"] = "M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10Z",
        ["Gauge"] = "M12 15l4-6 M12 22a10 10 0 1 0 0-20 10 10 0 0 0 0 20Z",
        ["Key"] = "m21 2-2 2m-1.5 1.5L14 9l-1.5-1.5-3 3L8 9 5 12l3 3 1.5-1.5 3 3 1.5-1.5 3.5 3.5 4-4-2-2 2-2-2-2 2-2Z M7 14l-4 4v3h3l4-4",
        ["Settings"] = "M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6Z M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-2.8 1.17V21a2 2 0 1 1-4 0v-.09A1.65 1.65 0 0 0 7.9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06A1.65 1.65 0 0 0 3 15a2 2 0 1 1 0-4h.09A1.65 1.65 0 0 0 4.6 9.9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06A1.65 1.65 0 0 0 9 4.6a2 2 0 1 1 4 0v.09A1.65 1.65 0 0 0 15 6.1a1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06A1.65 1.65 0 0 0 19.4 11a2 2 0 1 1 0 4Z"
    };

    // ---------------------------------------------------------- propriedades

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(LucideIcon),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeWidthProperty = DependencyProperty.Register(
        nameof(StrokeWidth), typeof(double), typeof(LucideIcon),
        new FrameworkPropertyMetadata(1.75, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// Cor do traço. Declarada aqui, e não herdada de <c>TextElement</c>, porque
    /// <see cref="FrameworkElement"/> não tem Foreground — a ligação
    /// <c>{Binding Foreground, RelativeSource=...}</c> do XAML depende disso.
    /// </summary>
    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(LucideIcon),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Nome do ícone (ex.: <c>Home</c>, <c>Wifi</c>, <c>MemoryStick</c>).</summary>
    public string Icon
    {
        get => (string)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>Espessura do traço no quadro de 24×24.</summary>
    public double StrokeWidth
    {
        get => (double)GetValue(StrokeWidthProperty);
        set => SetValue(StrokeWidthProperty, value);
    }

    /// <summary>Cor do traço.</summary>
    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    // ------------------------------------------------------------- desenho

    protected override Size MeasureOverride(Size availableSize)
    {
        var largura = double.IsInfinity(availableSize.Width) ? 20 : availableSize.Width;
        var altura = double.IsInfinity(availableSize.Height) ? 20 : availableSize.Height;
        return new Size(largura, altura);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var geometria = Resolver(Icon);
        if (geometria is null) return;

        var largura = ActualWidth <= 0 ? 20 : ActualWidth;
        var altura = ActualHeight <= 0 ? 20 : ActualHeight;
        var escala = Math.Min(largura, altura) / Quadro;
        if (escala <= 0) return;

        // A espessura é dividida pela escala para que o traço mantenha a mesma
        // proporção visual em qualquer tamanho, já que a transformação escala tudo.
        var caneta = new Pen(Foreground ?? Brushes.Black, StrokeWidth)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        caneta.Freeze();

        var deslocamentoX = (largura - Quadro * escala) / 2;
        var deslocamentoY = (altura - Quadro * escala) / 2;

        drawingContext.PushTransform(new TranslateTransform(deslocamentoX, deslocamentoY));
        drawingContext.PushTransform(new ScaleTransform(escala, escala));
        drawingContext.DrawGeometry(null, caneta, geometria);
        drawingContext.Pop();
        drawingContext.Pop();
    }

    private static Geometry? Resolver(string? nome)
    {
        if (string.IsNullOrWhiteSpace(nome)) return null;

        lock (CacheGate)
        {
            if (Cache.TryGetValue(nome, out var existente)) return existente;
            if (!Tracados.TryGetValue(nome, out var tracado)) return null;

            try
            {
                var geometria = Geometry.Parse(tracado);
                geometria.Freeze();
                Cache[nome] = geometria;
                return geometria;
            }
            catch
            {
                return null;
            }
        }
    }
}
