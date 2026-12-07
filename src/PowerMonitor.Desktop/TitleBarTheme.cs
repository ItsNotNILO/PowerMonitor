using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace PowerMonitor.Desktop;

/// <summary>
/// Deixa a barra de título (a do minimizar e maximizar) na cor do tema escolhido.
/// Windows 11 (build 22000 ou mais): usa as cores exatas do tema. Windows 10: só alterna entre barra escura e clara.
/// </summary>
internal static class TitleBarTheme
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    private static Color BrushColor(string key) =>
        Application.Current.Resources[key] is SolidColorBrush b ? b.Color : Colors.Gray;

    private static int ToColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    public static bool ThemeIsDark()
    {
        var bg = BrushColor("BgOuter");
        return 0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B < 128;
    }

    public static void Apply(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        var dark = ThemeIsDark() ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref dark, sizeof(int));

        var caption = ToColorRef(BrushColor("BgOuter"));
        var text = ToColorRef(BrushColor("TextPrimary"));
        var border = caption;
        DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
        DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref text, sizeof(int));
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
    }

    public static void ApplyToAll()
    {
        foreach (Window w in Application.Current.Windows) Apply(w);
    }

    /// <summary>Lê de volta o modo da barra: true escuro, false claro, null se esta versão do Windows não suporta.</summary>
    public static bool? IsDark(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return null;
        return DwmGetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, out var value, sizeof(int)) == 0 ? value == 1 : null;
    }
}
