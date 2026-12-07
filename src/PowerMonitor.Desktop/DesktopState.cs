using System.Runtime.InteropServices;
using System.Text;

namespace PowerMonitor.Desktop;

/// <summary>
/// Descobre se a área de trabalho está à mostra (Win+D, ou todas as janelas minimizadas). Nesse caso o Windows
/// coloca a área de trabalho na frente das outras janelas, e o widget precisa ficar acima dela para continuar visível.
/// </summary>
internal static class DesktopState
{
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    private const int DWMWA_CLOAKED = 14;

    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland"
    };

    private static string ClassOf(IntPtr hWnd)
    {
        var text = new StringBuilder(256);
        return GetClassName(hWnd, text, text.Capacity) > 0 ? text.ToString() : "";
    }

    public static bool ForegroundIsDesktop(out string foregroundClass)
    {
        var fg = GetForegroundWindow();
        foregroundClass = fg == IntPtr.Zero ? "" : ClassOf(fg);
        return foregroundClass is "Progman" or "WorkerW";
    }

    /// <summary>
    /// Verdadeiro quando não há nenhuma janela comum aberta e visível. O painel do PowerMonitor conta como janela comum
    /// (com ele aberto o widget fica atrás); o próprio widget não conta, por ser janela de ferramenta.
    /// </summary>
    public static bool NoWindowsOpen(out string blockerClass)
    {
        string found = "";
        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd) || IsIconic(hWnd)) return true;
            if ((Native.GetWindowLong(hWnd, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0) return true;
            if (GetWindowTextLength(hWnd) == 0) return true;
            if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return true;

            var cls = ClassOf(hWnd);
            if (IgnoredClasses.Contains(cls)) return true;

            if (GetWindowRect(hWnd, out var r) && (r.Right - r.Left < 60 || r.Bottom - r.Top < 60)) return true;

            found = cls;
            return false; // achou uma janela comum: para de procurar
        }, IntPtr.Zero);

        blockerClass = found;
        return found.Length == 0;
    }

    public static bool IsDesktopShown() => ForegroundIsDesktop(out _) || NoWindowsOpen(out _);

    public static string Describe()
    {
        var fgDesktop = ForegroundIsDesktop(out var fgClass);
        var none = NoWindowsOpen(out var blocker);
        return $"primeiro plano='{fgClass}' (area de trabalho: {fgDesktop}); nenhuma janela comum aberta: {none}" +
               (none ? "" : $" (primeira janela encontrada: '{blocker}')") + $"; area de trabalho a mostra: {fgDesktop || none}";
    }
}
