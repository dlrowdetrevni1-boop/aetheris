using Microsoft.Win32;
using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace DlrowOptimizer;

internal static class WindowsVisualService
{
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMSBT_MAINWINDOW = 2;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    public static void Apply(Window window)
    {
        if (window == null) return;
        if (!window.AllowsTransparency) ApplyBackdrop(window);
    }

    private static void ApplyBackdrop(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int backdrop = DWMSBT_MAINWINDOW;
            NativeMethods.DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            int dark = IsDarkMode() ? 1 : 0;
            NativeMethods.DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        }
        catch
        {
            // O fallback visual do WPF continua válido em versões sem suporte.
        }
    }

    private static void ApplyTheme()
    {
        bool dark = IsDarkMode();
        SetBrush("ThemeWindowBg", dark ? "#F21B1B1F" : "#F2FFFFFF");
        SetBrush("ThemeContentBg", dark ? "#F218181C" : "#F5FFFFFF");
        SetBrush("ThemeWindowStroke", dark ? "#3AFFFFFF" : "#D5DAE4");
        SetBrush("ThemeTitleBar", dark ? "#E61B1B1F" : "#E6FFFFFF");
        SetBrush("ThemeSurface", dark ? "#F2232328" : "#F2FFFFFF");
        SetBrush("ThemeSurfaceAlt", dark ? "#E62A2A30" : "#E8FFFFFF");
        SetBrush("ThemeRowHover", dark ? "#18FFFFFF" : "#DDEEF7FF");
        SetBrush("ThemeSidebarShell", dark ? "#E61F1F24" : "#E6FFFFFF");
        SetBrush("ThemeBorderSubtle", dark ? "#3CFFFFFF" : "#C9D0DC");
        SetBrush("ThemeTextStrong", dark ? "#F5F5F7" : "#111111");
        SetBrush("ThemeTextMid", dark ? "#C9C9D0" : "#444444");
        SetBrush("ThemeTextMuted", dark ? "#9696A0" : "#777777");
        SetBrush("ThemeAccent", dark ? "#FFFFFF" : "#000000");
        SetBrush("ThemeAccentHover", dark ? "#E5E5E8" : "#242424");
        SetBrush("ThemeAccentPressed", dark ? "#FFFFFF" : "#000000");
        SetBrush("ThemeNavHover", dark ? "#18FFFFFF" : "#10000000");
        SetBrush("ThemeAvatarBg", dark ? "#34343B" : "#E5E5E9");
        SetBrush("ThemeAvatarText", dark ? "#F5F5F7" : "#242428");
        SetBrush("PageBackground", dark ? "#F21B1B1F" : "#F2FFFFFF");
        SetBrush("SidebarBackground", dark ? "#E61F1F24" : "#E6FFFFFF");
        SetBrush("Surface", dark ? "#F2232328" : "#F2FFFFFF");
        SetBrush("BorderBrush", dark ? "#3CFFFFFF" : "#C9D0DC");
        SetBrush("TextPrimary", dark ? "#F5F5F7" : "#111111");
        SetBrush("TextSecondary", dark ? "#C9C9D0" : "#666666");
        SetBrush("TextTertiary", dark ? "#9696A0" : "#888888");
        SetBrush("SoftFill", dark ? "#25252B" : "#F0F0F2");
    }

    private static void SetBrush(string key, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex)!;
        Application.Current.Resources[key] = new SolidColorBrush(color);
    }

    private static bool IsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return Convert.ToInt32(key?.GetValue("AppsUseLightTheme", 1)) == 0;
        }
        catch
        {
            return false;
        }
    }

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(
            IntPtr hwnd, int attribute, ref int value, int valueSize);
    }
}
