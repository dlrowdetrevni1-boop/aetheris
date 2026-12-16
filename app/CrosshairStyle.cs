using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DlrowOptimizer;

/// <summary>Um desenho de mira. <see cref="StrokeHex"/> é a cor usada se a imagem não puder ser lida.</summary>
public sealed record CrosshairStyleDefinition(string Id, string Name, string AssetPath, string StrokeHex);

public static class CrosshairCatalog
{
    public static IReadOnlyList<CrosshairStyleDefinition> All { get; } =
    [
        new("cyan-plus", "Ciano", "pack://application:,,,/Assets/crosshair-cyan-plus.png", "#00D5D5"),
        new("white-center", "Branca com ponto", "pack://application:,,,/Assets/crosshair-white-center.png", "#FFFFFF"),
        new("white-dot", "Branca grossa", "pack://application:,,,/Assets/crosshair-white-dot.png", "#FFFFFF"),
        new("white-fine", "Branca larga", "pack://application:,,,/Assets/crosshair-white-fine.png", "#FFFFFF"),
        new("black-dot", "Preta", "pack://application:,,,/Assets/crosshair-black-dot.png", "#111111")
    ];

    /// <summary>As miras com a amostra pronta para a lista de escolha.</summary>
    public static IReadOnlyList<CrosshairChoice> LoadChoices(int pixelWidth) =>
        All.Select(style => new CrosshairChoice(style, LoadImage(style, pixelWidth))).ToList();

    /// <summary>
    /// A imagem da mira, decodificada já na largura em que vai aparecer: quatro dos arquivos têm
    /// 1024 px de lado e ocupariam 4 MB cada um na memória. Se o recurso não puder ser lido, a
    /// mira é desenhada com a cor do estilo.
    /// </summary>
    public static ImageSource LoadImage(CrosshairStyleDefinition style, int pixelWidth)
    {
        try
        {
            var resource = Application.GetResourceStream(new Uri(style.AssetPath, UriKind.Absolute));
            if (resource is not null)
            {
                using (resource.Stream)
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = pixelWidth;
                    bitmap.StreamSource = resource.Stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }
            }
        }
        catch (Exception exception)
        {
            // Um recurso ausente ou uma imagem inválida não derruba a tela: a mira é desenhada.
            AppLogger.Warning("A imagem da mira não foi lida", new { mira = style.Id, erro = exception.Message });
        }

        return Draw(style);
    }

    private static ImageSource Draw(CrosshairStyleDefinition style)
    {
        var color = ColorConverter.ConvertFromString(style.StrokeHex) is Color parsed ? parsed : Colors.White;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, 2.0) { StartLineCap = PenLineCap.Square, EndLineCap = PenLineCap.Square };
        pen.Freeze();
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(null, pen, Geometry.Parse("M48,12 L48,38 M48,58 L48,84 M12,48 L38,48 M58,48 L84,48")));
        group.Children.Add(new GeometryDrawing(brush, null, new EllipseGeometry(new Point(48, 48), 2.5, 2.5)));
        group.Freeze();
        return new DrawingImage(group);
    }
}

/// <summary>Uma mira na lista de escolha da tela Jogos, com a amostra já decodificada.</summary>
public sealed record CrosshairChoice(CrosshairStyleDefinition Style, ImageSource Preview)
{
    public string Name => Style.Name;
}
