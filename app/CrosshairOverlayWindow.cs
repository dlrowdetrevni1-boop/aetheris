using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DlrowOptimizer;

/// <summary>Overlay visual opcional. Não captura entrada e não altera o jogo.</summary>
public sealed class CrosshairOverlayWindow : Window
{
    private const int GwlExstyle = -20;
    private const int WsExTransparent = 0x20;
    private const int WsExToolwindow = 0x80;
    private const int WsExNoactivate = 0x08000000;
    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoactivate = 0x0010;
    private const uint SwpNosize = 0x0001;
    private const uint SwpNomove = 0x0002;
    private readonly Image _image = new()
    {
        Width = 96,
        Height = 96,
        Stretch = Stretch.Uniform,
        IsHitTestVisible = false,
        SnapsToDevicePixels = true
    };

    public CrosshairOverlayWindow(CrosshairStyleDefinition style)
    {
        Width = 96;
        Height = 96;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        Opacity = 1.0;
        WindowStartupLocation = WindowStartupLocation.Manual;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        Content = new Grid { Background = Brushes.Transparent, IsHitTestVisible = false, Children = { _image } };
        ApplyStyle(style);
        CenterOnVirtualDesktop();
    }

    public void ApplyStyle(CrosshairStyleDefinition style)
    {
        try
        {
            var uri = new Uri(style.AssetPath, UriKind.Absolute);
            var resource = Application.GetResourceStream(uri);
            if (resource is not null)
            {
                using (resource.Stream)
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = resource.Stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    _image.Source = bitmap;
                    return;
                }
            }
        }
        catch
        {
            // O fallback vetorial abaixo mantém a mira visível mesmo se o recurso falhar.
        }

        _image.Source = CreateVectorFallback(style);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        var exStyle = GetWindowLongPtr(handle, GwlExstyle).ToInt64();
        exStyle |= WsExTransparent | WsExToolwindow | WsExNoactivate;
        SetWindowLongPtr(handle, GwlExstyle, new IntPtr(exStyle));
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        CenterOnVirtualDesktop();
        Topmost = true;
        var handle = new WindowInteropHelper(this).Handle;
        SetWindowPos(handle, HwndTopmost, 0, 0, 0, 0, SwpNoactivate | SwpNosize | SwpNomove);
    }

    private void CenterOnVirtualDesktop()
    {
        Left = SystemParameters.VirtualScreenLeft + (SystemParameters.VirtualScreenWidth - Width) / 2.0;
        Top = SystemParameters.VirtualScreenTop + (SystemParameters.VirtualScreenHeight - Height) / 2.0;
    }

    private static ImageSource CreateVectorFallback(CrosshairStyleDefinition style)
    {
        Color color;
        try { color = (Color)ColorConverter.ConvertFromString(style.StrokeHex); }
        catch { color = Colors.White; }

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

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr32(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr handle, int index, IntPtr value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr32(IntPtr handle, int index, IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    private static IntPtr GetWindowLongPtr(IntPtr handle, int index) => IntPtr.Size == 8 ? GetWindowLongPtr64(handle, index) : GetWindowLongPtr32(handle, index);
    private static IntPtr SetWindowLongPtr(IntPtr handle, int index, IntPtr value) => IntPtr.Size == 8 ? SetWindowLongPtr64(handle, index, value) : SetWindowLongPtr32(handle, index, value);
}
