using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace PowerMonitor.Desktop;

/// <summary>Tema do Windows (claro ou escuro), usado pelos menus do widget e da bandeja. O painel tem o tema próprio.</summary>
internal static class WindowsTheme
{
    public static bool UsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var value = key?.GetValue("SystemUsesLightTheme") ?? key?.GetValue("AppsUseLightTheme");
            return value is not int i || i == 1;
        }
        catch
        {
            return true;
        }
    }

    private static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    /// <summary>Atualiza as cores dos menus (chaves WinMenu*) conforme o tema do Windows neste momento.</summary>
    public static void ApplyMenuBrushes()
    {
        var light = UsesLightTheme();
        var r = Application.Current.Resources;
        r["WinMenuBack"] = Brush(light ? "#F9F9F9" : "#2B2B2B");
        r["WinMenuFore"] = Brush(light ? "#1A1A1A" : "#FAFAFA");
        r["WinMenuHover"] = Brush(light ? "#E6E6E6" : "#3D3D3D");
        r["WinMenuBorder"] = Brush(light ? "#D0D0D0" : "#4A4A4A");
        r["WinMenuCheck"] = Brush(light ? "#0C447C" : "#7AB7FF");
    }
}
