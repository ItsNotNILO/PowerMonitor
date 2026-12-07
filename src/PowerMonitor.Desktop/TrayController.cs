using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PowerMonitor.Desktop;

/// <summary>
/// Ícone na bandeja do sistema (único arquivo que usa WinForms). O menu segue o tema do Windows, com bordas
/// arredondadas, e o ícone ganha um contorno neon da cor da bandeira tarifária ativa (opcionalmente piscando).
/// </summary>
internal sealed class TrayController : IDisposable
{
    private sealed record Palette(Color Back, Color Fore, Color Hover, Color Border, Color Separator, Color Check);

    private static readonly Palette DarkPalette = new(
        Color.FromArgb(0x2B, 0x2B, 0x2B), Color.FromArgb(0xFA, 0xFA, 0xFA), Color.FromArgb(0x3D, 0x3D, 0x3D),
        Color.FromArgb(0x4A, 0x4A, 0x4A), Color.FromArgb(0x4A, 0x4A, 0x4A), Color.FromArgb(0x7A, 0xB7, 0xFF));

    private static readonly Palette LightPalette = new(
        Color.FromArgb(0xF9, 0xF9, 0xF9), Color.FromArgb(0x1A, 0x1A, 0x1A), Color.FromArgb(0xE6, 0xE6, 0xE6),
        Color.FromArgb(0xD0, 0xD0, 0xD0), Color.FromArgb(0xDD, 0xDD, 0xDD), Color.FromArgb(0x0C, 0x44, 0x7C));

    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _startupItem;
    private readonly ToolStripMenuItem _widgetItem;
    private readonly ToolStripMenuItem _blinkItem;
    private readonly System.Windows.Forms.Timer _blinkTimer = new() { Interval = 700 };
    private readonly Dictionary<string, (Icon Bright, Icon Dim)> _icons = new();

    private string? _flag;
    private bool _blink;
    private bool _bright = true;
    private bool _menuDark;
    private Region? _region;

    /// <param name="setStartup">Liga/desliga o início com o Windows. Devolve null se deu certo, ou a mensagem de erro.</param>
    public TrayController(Action open, Action exit, Func<bool> startupEnabled, Func<bool, string?> setStartup,
        Func<bool> widgetEnabled, Action<bool> setWidget, Func<bool> blinkEnabled, Action<bool> setBlink)
    {
        _menu = new ContextMenuStrip { Font = new Font("Segoe UI", 9.5f), Padding = new Padding(0, 4, 0, 4) };

        var openItem = new ToolStripMenuItem("Abrir painel") { Font = new Font(_menu.Font, FontStyle.Bold) };
        openItem.Click += (_, _) => open();

        _widgetItem = new ToolStripMenuItem("Mostrar widget") { Checked = widgetEnabled() };
        _widgetItem.Click += (_, _) => setWidget(!_widgetItem.Checked);

        _blinkItem = new ToolStripMenuItem("Piscar com a cor da bandeira") { Checked = blinkEnabled() };
        _blinkItem.Click += (_, _) => setBlink(!_blinkItem.Checked);

        _startupItem = new ToolStripMenuItem("Iniciar com o Windows") { Checked = startupEnabled() };
        _startupItem.Click += (_, _) =>
        {
            var wanted = !_startupItem.Checked;
            var error = setStartup(wanted);
            if (error is null) _startupItem.Checked = wanted;
            else _icon?.ShowBalloonTip(6000, "PowerMonitor", error, ToolTipIcon.Warning);
        };

        var exitItem = new ToolStripMenuItem("Sair");
        exitItem.Click += (_, _) => exit();

        _menu.Items.AddRange(new ToolStripItem[]
        {
            openItem, _widgetItem, _blinkItem, _startupItem, new ToolStripSeparator(), exitItem
        });

        _menu.Opening += (_, _) => RefreshMenuStyle();
        _menu.Opened += (_, _) => ApplyRoundedRegion();
        _menu.SizeChanged += (_, _) => ApplyRoundedRegion();

        _blink = _blinkItem.Checked;
        _icon = new NotifyIcon { Text = "PowerMonitor", ContextMenuStrip = _menu, Visible = true };
        _icon.DoubleClick += (_, _) => open();
        RefreshIcon();
        RefreshMenuStyle();

        _blinkTimer.Tick += (_, _) =>
        {
            _bright = !_bright;
            RefreshIcon();
        };
    }

    public bool Visible => _icon.Visible;

    public string? Flag => _flag;

    public bool MenuIsDark => _menuDark;

    public bool MenuIsRounded => _menu.Region is not null;

    public void SetText(string text) => _icon.Text = text.Length > 63 ? text[..63] : text;

    public void Balloon(string title, string text) => _icon.ShowBalloonTip(4000, title, text, ToolTipIcon.Info);

    public void SetWidgetChecked(bool on) => _widgetItem.Checked = on;

    /// <summary>Cor do contorno do ícone: "green", "yellow", "red" ou null (sem contorno).</summary>
    public void SetFlag(string? flag)
    {
        _flag = flag;
        _bright = true;
        RefreshIcon();
    }

    public void SetBlink(bool on)
    {
        _blink = on;
        _blinkItem.Checked = on;
        _bright = true;
        RefreshIcon();
    }

    /// <summary>O menu usa o tema do Windows (claro ou escuro), não o do painel.</summary>
    internal static bool WindowsUsesLightTheme() => WindowsTheme.UsesLightTheme();

    public void RefreshMenuStyle()
    {
        _menuDark = !WindowsUsesLightTheme();
        var palette = _menuDark ? DarkPalette : LightPalette;
        _menu.Renderer = new TrayMenuRenderer(palette);
        _menu.BackColor = palette.Back;
        _menu.ForeColor = palette.Fore;
        foreach (ToolStripItem item in _menu.Items) item.ForeColor = palette.Fore;
        ApplyRoundedRegion();
    }

    private void ApplyRoundedRegion()
    {
        var size = _menu.Width > 0 && _menu.Height > 0 ? _menu.Size : _menu.PreferredSize;
        if (size.Width <= 0 || size.Height <= 0) size = new Size(230, 190); // ainda sem medida: valor provisório, corrigido ao abrir
        using var path = RoundedRect(new Rectangle(Point.Empty, size), 10);
        var old = _region;
        _region = new Region(path);
        _menu.Region = _region;
        old?.Dispose();
    }

    // ---------- ícone ----------
    private static Color? FlagColor(string? flag) => flag switch
    {
        "green" => Color.FromArgb(57, 255, 20),
        "yellow" => Color.FromArgb(255, 214, 10),
        "red" => Color.FromArgb(255, 59, 48),
        _ => null
    };

    private void RefreshIcon()
    {
        var key = _flag ?? "none";
        if (!_icons.TryGetValue(key, out var pair))
        {
            var color = FlagColor(_flag);
            pair = (BuildIcon(color, true), BuildIcon(color, false));
            _icons[key] = pair;
        }

        var blinking = _blink && _flag is not null;
        _icon.Icon = blinking && !_bright ? pair.Dim : pair.Bright;
        _blinkTimer.Enabled = blinking;
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    private static Icon BuildIcon(Color? ring, bool bright)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            if (ring is { } c)
            {
                using var glow = new Pen(Color.FromArgb(bright ? 120 : 40, c), 4.5f);
                g.DrawEllipse(glow, 2f, 2f, 28f, 28f);
                using var pen = new Pen(Color.FromArgb(bright ? 255 : 110, c), 2.4f);
                g.DrawEllipse(pen, 2f, 2f, 28f, 28f);
            }

            var inset = ring is null ? 0.5f : 4.5f;
            using var circle = new SolidBrush(Color.FromArgb(0x0C, 0x44, 0x7C));
            g.FillEllipse(circle, inset, inset, 32f - 2f * inset, 32f - 2f * inset);

            var scale = ring is null ? 1.05f : 0.8f;
            g.TranslateTransform(16, 16);
            g.ScaleTransform(scale, scale);
            g.TranslateTransform(-16, -16);
            using var bolt = new SolidBrush(Color.FromArgb(0xB5, 0xD4, 0xF4));
            g.FillPolygon(bolt, new[]
            {
                new PointF(18, 4), new PointF(8, 18), new PointF(15, 18),
                new PointF(13, 28), new PointF(24, 13), new PointF(17, 13)
            });
        }
        var handle = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(handle).Clone();
        DestroyIcon(handle);
        return icon;
    }

    // ---------- menu arredondado ----------
    private static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class TrayMenuRenderer : ToolStripProfessionalRenderer
    {
        private readonly Palette _p;

        public TrayMenuRenderer(Palette palette) : base(new ProfessionalColorTable()) => _p = palette;

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var brush = new SolidBrush(_p.Back);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = RoundedRect(new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1), 10);
            using var pen = new Pen(_p.Border);
            e.Graphics.DrawPath(pen, path);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            // sem faixa lateral
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = RoundedRect(new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2), 6);
            using var brush = new SolidBrush(_p.Hover);
            e.Graphics.FillPath(brush, path);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            var y = e.Item.Height / 2;
            using var pen = new Pen(_p.Separator);
            e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? _p.Fore : Color.Gray;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(_p.Check, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            e.Graphics.DrawLines(pen, new[]
            {
                new Point(r.Left + 4, r.Top + r.Height / 2),
                new Point(r.Left + r.Width / 2 - 1, r.Bottom - 5),
                new Point(r.Right - 4, r.Top + 5)
            });
        }
    }

    public void Dispose()
    {
        _blinkTimer.Stop();
        _blinkTimer.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _region?.Dispose();
        foreach (var (bright, dim) in _icons.Values)
        {
            bright.Dispose();
            dim.Dispose();
        }
    }
}
