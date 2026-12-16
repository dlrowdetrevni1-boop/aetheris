using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>
/// A mira desenhada por cima das outras janelas, no centro do monitor principal. Não recebe
/// cliques nem teclado e não toca no jogo: é só uma janela transparente sempre visível.
/// </summary>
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
        // O título não aparece: é como leitores de tela e ferramentas de automação reconhecem a janela.
        Title = "Mira do Aetheris";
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
        CenterOnPrimaryMonitor();
    }

    // 192 px cobrem os 96 pontos da janela até 200% de escala do Windows.
    public void ApplyStyle(CrosshairStyleDefinition style) => _image.Source = CrosshairCatalog.LoadImage(style, 192);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        var exStyle = GetWindowLongPtr(handle, GwlExstyle).ToInt64();
        exStyle |= WsExTransparent | WsExToolwindow | WsExNoactivate;
        SetWindowLongPtr(handle, GwlExstyle, new IntPtr(exStyle));

        // Um jogo que troca a resolução do monitor principal muda o centro dele.
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        base.OnClosed(e);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        CenterOnPrimaryMonitor();
    }

    // O aviso vem de uma thread do sistema. Com prioridade baixa, a tela já releu as medidas novas
    // do monitor; uma janela fechada nesse meio-tempo fica como está.
    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible) CenterOnPrimaryMonitor();
        }, DispatcherPriority.Background);

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        CenterOnPrimaryMonitor();
        Topmost = true;
        var handle = new WindowInteropHelper(this).Handle;
        SetWindowPos(handle, HwndTopmost, 0, 0, 0, 0, SwpNoactivate | SwpNosize | SwpNomove);
    }

    // O centro da área de trabalho inteira cairia na emenda entre dois monitores. O monitor
    // principal começa em (0, 0), e é nele que os jogos abrem por padrão.
    private void CenterOnPrimaryMonitor()
    {
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2.0;
        Top = (SystemParameters.PrimaryScreenHeight - Height) / 2.0;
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
