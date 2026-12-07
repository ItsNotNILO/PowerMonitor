using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Interop;
using PowerMonitor.Core.Collection;

namespace PowerMonitor.Desktop;

/// <summary>Mini janela flutuante: consumo atual em watts e o valor em reais.</summary>
public partial class WidgetWindow : Window
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const uint SWP_NOZORDER = 0x0004;
    private static readonly IntPtr HWND_BOTTOM = new(1);

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    private bool _alwaysOnTop;
    private bool _desktopShown;
    private bool _closed;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(400) };

    public WidgetWindow()
    {
        InitializeComponent();
        ApplyBackgroundOpacity();
        _watch.Tick += (_, _) => Watch();
        StateChanged += (_, _) => RestoreIfMinimized();
        Closed += (_, _) =>
        {
            _closed = true;
            _watch.Stop();
        };
    }

    /// <summary>Quantas vezes o widget foi reposto depois de minimizado ou escondido (por exemplo, pelo Win+D).</summary>
    public int RestoredCount { get; private set; }

    public bool DesktopShown => _desktopShown;

    public event Action<bool>? AlwaysOnTopChanged;

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public ContextMenu WidgetMenu => Root.ContextMenu;

    /// <summary>
    /// Falso (padrão): o widget fica só na área de trabalho, sempre atrás das outras janelas, sem tomar o foco e
    /// fora do Alt+Tab. Verdadeiro: fica à frente de tudo.
    /// </summary>
    public bool AlwaysOnTop
    {
        get => _alwaysOnTop;
        set
        {
            _alwaysOnTop = value;
            TopmostItem.IsChecked = value;
            Topmost = value;
            if (!value) SendToBottom();
        }
    }

    private double _backgroundOpacity = 0.96;

    /// <summary>
    /// Transparência só do fundo do cartão do widget (13.17 Corrigido2, piso zerado na Corrigido4): 0,00 a 1,00 (1 = fundo opaco).
    /// O texto, os watts e o selo ficam sempre opacos — só o fundo (BgCard) ganha o alfa. Padrão 0,96.
    /// Antes a opacidade ia no cartão inteiro (Root.Opacity) e apagava o texto junto; era isso que o usuário
    /// não queria: transparente era só o fundo.
    /// </summary>
    public double WidgetOpacity
    {
        get => _backgroundOpacity;
        set
        {
            _backgroundOpacity = Math.Clamp(value, 0.0, 1.0);
            ApplyBackgroundOpacity();
        }
    }

    /// <summary>Opacidade do cartão em si (sempre 1: só o fundo é transparente).</summary>
    public double WidgetRootOpacity => Root.Opacity;

    /// <summary>Espessura da borda do cartão (13.17 Corrigido4: sem borda — sempre 0), para o autoteste.</summary>
    public Thickness WidgetBorderThickness => Root.BorderThickness;

    /// <summary>Alfa do fundo do cartão, para o autoteste (0–255).</summary>
    public byte WidgetBackgroundAlpha => (Root.Background as SolidColorBrush)?.Color.A ?? 255;

    /// <summary>Cor do fundo do cartão, para o autoteste.</summary>
    public Color WidgetBackgroundColor => (Root.Background as SolidColorBrush)?.Color ?? Colors.White;

    /// <summary>Reaplica a transparência do fundo com a cor BgCard do tema atual (chamar ao trocar claro/escuro).</summary>
    public void RefreshBackgroundOpacity() => ApplyBackgroundOpacity();

    private void ApplyBackgroundOpacity()
    {
        Root.Opacity = 1;
        var baseColor = Application.Current?.Resources["BgCard"] is SolidColorBrush b ? b.Color : Colors.White;
        Root.Background = new SolidColorBrush(Color.FromArgb(
            (byte)Math.Round(_backgroundOpacity * 255), baseColor.R, baseColor.G, baseColor.B));
    }

    public void SendToBottom()
    {
        var hwnd = Handle;
        if (hwnd != IntPtr.Zero)
            Native.SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = Handle;
        Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE,
            Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
        HwndSource.FromHwnd(hwnd)?.AddHook(WindowHook);
        if (!_alwaysOnTop) SendToBottom();
        _watch.Start();
    }

    private void RestoreIfMinimized()
    {
        if (_closed || WindowState != WindowState.Minimized) return;
        WindowState = WindowState.Normal;
        RestoredCount++;
    }

    /// <summary>
    /// Com a área de trabalho à mostra (Win+D), o Windows a coloca na frente das outras janelas e o widget, que fica
    /// no fundo, sumiria. Nesse momento ele sobe para a frente; quando há janelas abertas, volta para o fundo.
    /// Também recoloca o widget se ele tiver sido minimizado ou escondido.
    /// </summary>
    private void Watch()
    {
        if (_closed) return;
        RestoreIfMinimized();
        if (!IsVisible)
        {
            Show();
            RestoredCount++;
        }
        if (_alwaysOnTop) return;

        var shown = DesktopState.IsDesktopShown();
        if (shown == _desktopShown) return;
        _desktopShown = shown;
        Topmost = shown;
        if (!shown) SendToBottom();
    }

    // Toda tentativa de subir o widget na pilha de janelas (clique, ativação, outro programa) é trocada por "ir para o fundo".
    private IntPtr WindowHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_WINDOWPOSCHANGING && !_alwaysOnTop && !_desktopShown)
        {
            var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            pos.hwndInsertAfter = HWND_BOTTOM;
            pos.flags &= ~SWP_NOZORDER;
            Marshal.StructureToPtr(pos, lParam, false);
        }
        return IntPtr.Zero;
    }

    private void OnMenuOpened(object sender, RoutedEventArgs e) => WindowsTheme.ApplyMenuBrushes();

    private void OnTopmostClick(object sender, RoutedEventArgs e)
    {
        AlwaysOnTop = TopmostItem.IsChecked;
        AlwaysOnTopChanged?.Invoke(_alwaysOnTop);
    }

    public event Action? CloseRequested;
    public event Action? OpenRequested;
    public event Action<double, double>? Moved;

    public string WattsTextValue => WattsText.Text;

    /// <summary>Texto do selo ao lado dos watts (para o autoteste).</summary>
    public string BadgeTextValue => OriginText.Text;

    /// <summary>Fundo do selo ao lado dos watts (para o autoteste).</summary>
    public Brush BadgeBackground => OriginBadge.Background;

    /// <summary>Cor do texto do selo ao lado dos watts (para o autoteste).</summary>
    public Brush BadgeForeground => OriginText.Foreground;

    private static string Money(double v) =>
        v >= 0.01 || v == 0 ? "R$ " + v.ToString("0.00", Pt) : "R$ " + v.ToString("0.0000", Pt);

    /// <summary>
    /// O selo mostra o tipo da medição do total, igual ao selo do Geral do painel: só medido (verde), só estimado
    /// (laranja) ou os dois misturados (roxo, híbrido). Usa o mesmo texto e as mesmas cores do painel.
    /// </summary>
    public void SetValues(double watts, double costPerHour, double todayCost, SourceMode mode)
    {
        WattsText.Text = watts.ToString("0", Pt);
        CostNowText.Text = Money(costPerHour) + " por hora";
        CostDayText.Text = "Hoje: " + Money(todayCost);
        var (text, background, foreground) = mode switch
        {
            SourceMode.Measured => ("Medido", "OkBg", "OkText"),
            SourceMode.Hybrid => ("Híbrido", "HybridBg", "HybridText"),
            _ => ("Estimado", "WarnBg", "WarnText")
        };
        OriginText.Text = text;
        OriginBadge.SetResourceReference(Border.BackgroundProperty, background);
        OriginText.SetResourceReference(TextBlock.ForegroundProperty, foreground);
    }

    /// <summary>Posição salva, ou o canto inferior direito da área de trabalho na primeira vez.</summary>
    public void PlaceAt(double? left, double? top)
    {
        var work = SystemParameters.WorkArea;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var l = left ?? work.Right - 240;
        var t = top ?? work.Bottom - 130;
        Left = Math.Clamp(l, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 80);
        Top = Math.Clamp(t, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 50);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try
        {
            DragMove();
            Moved?.Invoke(Left, Top);
        }
        catch (InvalidOperationException) { }
    }

    private void OnOpen(object sender, RoutedEventArgs e) => OpenRequested?.Invoke();

    private void OnClose(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
