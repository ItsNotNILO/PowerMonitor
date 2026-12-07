using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PowerMonitor.Core.Collection;
using PowerMonitor.Core.Plugs;

namespace PowerMonitor.Desktop;

/// <summary>
/// Linha de botões de tomada: "Todas" (quando há duas ou mais), depois as tomadas, as fixadas primeiro. Cada botão tem uma bolinha que
/// mostra se a tomada está respondendo e um espaço reservado para o alfinete (verde se fixada; cinza ao passar o mouse se não).
/// Clique abre a tomada; duplo clique abre as configurações; botão direito abre o menu (Renomear, Configurações, Fixar ou Desafixar,
/// Ocultar). Quando não cabem todos, os que sobram vão para o botão "+N", que abre uma lista com busca e com as tomadas ocultas
/// (com a opção de mostrar de novo). A tomada escolhida nunca fica escondida no "+N".
/// Feita só em código (sem XAML); quem usa escuta os eventos e decide o que fazer.
/// </summary>
internal sealed class PlugChipBar : Grid
{
    private const int MaxNameLength = 30;

    private sealed class Entry
    {
        public Entry(string id, PlugConfig? plug, Border chip, Ellipse? dot, Border? pinSlot)
        {
            Id = id;
            Plug = plug;
            Chip = chip;
            Dot = dot;
            PinSlot = pinSlot;
        }

        public string Id { get; }
        public PlugConfig? Plug { get; }
        public Border Chip { get; }
        public Ellipse? Dot { get; }
        public Border? PinSlot { get; }
        public string Title => Plug?.Name ?? "Todas";
    }

    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Border _more;
    private readonly TextBlock _moreText;
    private readonly Popup _popup;
    private readonly TextBox _search;
    private readonly StackPanel _list = new();
    private readonly List<Entry> _entries = new();
    private readonly Dictionary<string, (double? Watts, bool Online)> _status = new();
    private List<Entry> _shown = new();
    private List<Entry> _overflow = new();
    private List<PlugConfig> _plugs = new();
    private string _selectedId = "";
    private string? _renamingId;
    private Action? _cancelRename;
    private int _hiddenCount;

    /// <summary>Pedido de abrir uma visão: o id de uma tomada, ou "measured" para o botão Todas.</summary>
    public event Action<string>? ViewRequested;

    /// <summary>Pedido de abrir as configurações da tomada (duplo clique ou menu).</summary>
    public event Action<string>? SettingsRequested;

    /// <summary>Pedido de fixar (true) ou desafixar (false) a tomada.</summary>
    public event Action<string, bool>? PinRequested;

    /// <summary>Pedido de ocultar a tomada da linha (ela continua medindo e somando no Geral).</summary>
    public event Action<string>? HideRequested;

    /// <summary>Pedido de mostrar de novo uma tomada oculta.</summary>
    public event Action<string>? ShowRequested;

    /// <summary>O novo nome de uma tomada, já aparado e diferente do atual.</summary>
    public event Action<string, string>? RenameRequested;

    public PlugChipBar()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(_chips, 0);
        Children.Add(_chips);

        _moreText = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var glyph = new TextBlock
        {
            Text = "\uE721", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12,
            Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center
        };
        _more = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 4, 12, 4),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Visibility = Visibility.Collapsed,
            ToolTip = "Ver todas as tomadas, buscar pelo nome e mostrar as ocultas",
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, _moreText } }
        };
        _more.SetResourceReference(Border.BorderBrushProperty, "Line");
        _more.SetResourceReference(TextElement.ForegroundProperty, "AccentText");
        _more.MouseLeftButtonUp += (_, _) => OpenPopup();
        SetColumn(_more, 1);
        Children.Add(_more);

        var hint = new TextBlock { Text = "Buscar tomada", FontSize = 11, Margin = new Thickness(2, 0, 0, 3) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        _search = new TextBox { Padding = new Thickness(8, 5, 8, 5), FontSize = 13, Margin = new Thickness(0, 0, 0, 6) };
        _search.SetResourceReference(Control.BackgroundProperty, "InputBg");
        _search.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        _search.SetResourceReference(Control.BorderBrushProperty, "Line");
        _search.TextChanged += (_, _) => FillList(_search.Text);

        var panel = new StackPanel { Width = 320 };
        panel.Children.Add(hint);
        panel.Children.Add(_search);
        panel.Children.Add(new ScrollViewer
        {
            MaxHeight = 300,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _list
        });
        var card = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(10), Margin = new Thickness(6), Child = panel };
        card.SetResourceReference(Border.BackgroundProperty, "BgCard");
        card.SetResourceReference(Border.BorderBrushProperty, "Line");
        card.SetResourceReference(TextElement.ForegroundProperty, "TextPrimary");

        _popup = new Popup
        {
            PlacementTarget = _more,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            Child = card
        };

        SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) Relayout();
        };
    }

    // ---------- montagem ----------

    /// <summary>
    /// Refaz os botões. Recebe todas as tomadas: as ocultas ficam de fora da linha (e vão para a lista do "+N"); as fixadas vêm
    /// primeiro; "Todas" só aparece com duas ou mais visíveis.
    /// </summary>
    public void Rebuild(IReadOnlyList<PlugConfig> plugs, IReadOnlyList<PlugStatus>? statuses)
    {
        CancelRename();
        _plugs = plugs.ToList();
        _hiddenCount = SourceViews.HiddenPlugs(plugs).Count;
        _status.Clear();
        if (statuses is not null)
        {
            foreach (var s in statuses) _status[s.Plug.Id] = (s.Watts, s.Online);
        }

        _entries.Clear();
        if (SourceViews.ShowAllChip(plugs)) _entries.Add(MakeChip(SourceViews.Measured, "Todas", null));
        foreach (var plug in SourceViews.ChipOrder(plugs)) _entries.Add(MakeChip(plug.Id, plug.Name, plug));

        foreach (var entry in _entries)
        {
            ApplyStyle(entry);
            UpdateDot(entry);
        }

        Relayout();
    }

    /// <summary>A bolinha de cada botão acompanha se a tomada respondeu na última leitura.</summary>
    public void UpdateStatus(IReadOnlyList<PlugStatus> statuses)
    {
        foreach (var s in statuses) _status[s.Plug.Id] = (s.Watts, s.Online);
        foreach (var entry in _entries) UpdateDot(entry);
    }

    /// <summary>Marca o botão da visão escolhida (uma tomada, ou Todas no Medido). No Geral e no Estimado nenhum fica marcado.</summary>
    public void UpdateSelection(string viewId)
    {
        if (_selectedId == viewId) return; // a cada leitura (2 s) a tela repete a mesma escolha: não refaz a linha à toa
        _selectedId = viewId;
        foreach (var entry in _entries) ApplyStyle(entry);
        Relayout(); // se a tomada escolhida estava no +N, ela passa a aparecer na linha
    }

    private Entry MakeChip(string id, string text, PlugConfig? plug)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        Ellipse? dot = null;
        if (plug is not null)
        {
            dot = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(dot);
        }

        row.Children.Add(new TextBlock
        {
            Text = text, FontSize = 12, MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        });

        // espaço do alfinete: sempre reservado, para o botão não mudar de largura ao passar o mouse
        Border? pinSlot = null;
        if (plug is not null)
        {
            var pinGlyph = new TextBlock
            {
                Text = plug.Pinned ? "\uE840" : "\uE718", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            if (plug.Pinned) pinGlyph.SetResourceReference(TextBlock.ForegroundProperty, "BarMea");
            pinSlot = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Margin = new Thickness(6, 0, -6, 0),
                Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = pinGlyph,
                Opacity = plug.Pinned ? 1 : 0, IsHitTestVisible = plug.Pinned,
                ToolTip = plug.Pinned ? "Desafixar" : "Fixar na linha de tomadas"
            };
            var pinned = plug.Pinned;
            var plugId = plug.Id;
            pinSlot.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true; // o clique no alfinete não abre a tomada
                PinRequested?.Invoke(plugId, !pinned);
            };
            row.Children.Add(pinSlot);
        }

        var chip = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 4, 12, 4),
            Margin = new Thickness(0, 0, 8, 0),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            ToolTip = plug is null ? "Soma de todas as tomadas" : text,
            Child = row
        };
        var entry = new Entry(id, plug, chip, dot, pinSlot);

        chip.MouseLeftButtonDown += (_, e) =>
        {
            // duplo clique abre as configurações (o primeiro clique já selecionou a tomada)
            if (e.ClickCount == 2 && plug is not null && _renamingId is null)
            {
                e.Handled = true;
                SettingsRequested?.Invoke(id);
            }
        };
        chip.MouseLeftButtonUp += (_, _) =>
        {
            if (_renamingId is null) Request(id);
        };

        if (plug is not null)
        {
            chip.MouseEnter += (_, _) => SetHover(entry, true);
            chip.MouseLeave += (_, _) => SetHover(entry, false);
            chip.ContextMenuOpening += (_, _) => WindowsTheme.ApplyMenuBrushes();
            chip.ContextMenu = BuildMenu(plug);
        }

        return entry;
    }

    /// <summary>Ao passar o mouse, o alfinete aparece (cinza) nas tomadas não fixadas; nas fixadas ele já está lá, em verde.</summary>
    private static void SetHover(Entry entry, bool hover)
    {
        if (entry.Plug is not { Pinned: false } || entry.PinSlot is null) return;
        entry.PinSlot.Opacity = hover ? 0.9 : 0;
        entry.PinSlot.IsHitTestVisible = hover;
    }

    private ContextMenu BuildMenu(PlugConfig plug)
    {
        var menu = new ContextMenu();
        if (Application.Current.TryFindResource("PmContextMenu") is Style menuStyle) menu.Style = menuStyle;
        if (Application.Current.TryFindResource("PmMenuItem") is Style itemStyle) menu.ItemContainerStyle = itemStyle;

        void Add(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        Add("Renomear", () => BeginRename(plug.Id));
        Add("Configurações", () => SettingsRequested?.Invoke(plug.Id));
        Add(plug.Pinned ? "Desafixar" : "Fixar", () => PinRequested?.Invoke(plug.Id, !plug.Pinned));
        Add("Ocultar", () => HideRequested?.Invoke(plug.Id));
        return menu;
    }

    private void ApplyStyle(Entry entry)
    {
        var selected = entry.Id == _selectedId;
        if (selected)
        {
            entry.Chip.SetResourceReference(Border.BackgroundProperty, "OkBg");
            entry.Chip.SetResourceReference(Border.BorderBrushProperty, "BarMea");
            entry.Chip.SetResourceReference(TextElement.ForegroundProperty, "OkText");
            TextElement.SetFontWeight(entry.Chip, FontWeights.Medium);
        }
        else
        {
            entry.Chip.Background = Brushes.Transparent;
            entry.Chip.SetResourceReference(Border.BorderBrushProperty, "Line");
            entry.Chip.SetResourceReference(TextElement.ForegroundProperty, "TextSecondary");
            TextElement.SetFontWeight(entry.Chip, FontWeights.Normal);
        }
    }

    private void UpdateDot(Entry entry)
    {
        if (entry.Dot is null || entry.Plug is null) return;
        entry.Dot.SetResourceReference(Shape.FillProperty, IsOnline(entry.Id) ? "BarMea" : "DotNoneStroke");
    }

    private void Request(string id) => ViewRequested?.Invoke(id);

    // ---------- renomear no próprio botão ----------

    /// <summary>
    /// Troca o nome do botão por uma caixa de texto: Enter ou sair da caixa salva, Esc cancela. Se o botão está escondido no "+N",
    /// abre as configurações da tomada, que têm o mesmo campo de nome.
    /// </summary>
    public void BeginRename(string id)
    {
        var entry = _entries.FirstOrDefault(e => e.Id == id && e.Plug is not null);
        if (entry?.Plug is not { } plug) return;
        if (!_shown.Contains(entry))
        {
            SettingsRequested?.Invoke(id);
            return;
        }

        CancelRename();
        var box = new TextBox
        {
            Text = plug.Name, MaxLength = MaxNameLength, Width = 150, FontSize = 12, Padding = new Thickness(4, 0, 4, 0),
            BorderThickness = new Thickness(1), VerticalContentAlignment = VerticalAlignment.Center
        };
        box.SetResourceReference(Control.BackgroundProperty, "InputBg");
        box.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        box.SetResourceReference(Control.BorderBrushProperty, "BarMea");

        var original = entry.Chip.Child;
        _renamingId = id;
        var finished = false;
        void Finish(bool commit)
        {
            if (finished) return;
            finished = true;
            _renamingId = null;
            _cancelRename = null;
            entry.Chip.Child = original;
            if (commit) CommitRename(plug, box.Text);
        }

        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Finish(true);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Finish(false);
            }
        };
        box.LostKeyboardFocus += (_, _) => Finish(true);
        _cancelRename = () => Finish(false);

        entry.Chip.Child = box;
        _ = Dispatcher.InvokeAsync(() =>
        {
            Keyboard.Focus(box);
            box.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void CancelRename()
    {
        var cancel = _cancelRename;
        _cancelRename = null;
        cancel?.Invoke();
    }

    /// <summary>Nome vazio ou igual ao atual não muda nada; o resto é aparado e vira um pedido de renomear.</summary>
    private void CommitRename(PlugConfig plug, string text)
    {
        var name = (text ?? "").Trim();
        if (name.Length == 0 || name == plug.Name) return;
        if (name.Length > MaxNameLength) name = name[..MaxNameLength];
        RenameRequested?.Invoke(plug.Id, name);
    }

    // ---------- o que cabe na linha ----------

    private void Relayout()
    {
        _chips.Children.Clear();
        _shown = new List<Entry>();
        _overflow = new List<Entry>();
        var hiddenLabel = $"Ocultas ({_hiddenCount})";
        if (_entries.Count == 0)
        {
            _moreText.Text = hiddenLabel;
            _more.Visibility = _hiddenCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        var infinite = new Size(double.PositiveInfinity, double.PositiveInfinity);
        var widths = new List<double>();
        foreach (var entry in _entries)
        {
            entry.Chip.Measure(infinite);
            widths.Add(entry.Chip.DesiredSize.Width);
        }

        // o botão "+N" ou "Ocultas (n)" ocupa o fim da linha: mede o mais largo dos dois para sobrar lugar
        _moreText.Text = _hiddenCount > 0 ? hiddenLabel : "+" + _entries.Count;
        _more.Measure(infinite);
        var moreWidth = _more.DesiredSize.Width + 6;
        var available = ActualWidth;

        List<Entry> shown;
        if (available <= 0 || widths.Sum() + (_hiddenCount > 0 ? moreWidth : 0) <= available)
        {
            shown = _entries.ToList();
        }
        else
        {
            var room = available - moreWidth;
            var used = 0.0;
            var fit = 0;
            for (var i = 0; i < widths.Count; i++)
            {
                if (used + widths[i] > room) break;
                used += widths[i];
                fit++;
            }

            fit = Math.Max(fit, 1);
            shown = _entries.Take(fit).ToList();
            var selectedIndex = _entries.FindIndex(e => e.Id == _selectedId);
            if (selectedIndex >= fit) shown[fit - 1] = _entries[selectedIndex]; // a tomada escolhida nunca fica escondida
        }

        foreach (var entry in shown) _chips.Children.Add(entry.Chip);
        _shown = shown;
        _overflow = _entries.Where(e => !shown.Contains(e)).ToList();
        _moreText.Text = _overflow.Count > 0 ? "+" + _overflow.Count : hiddenLabel;
        _more.Visibility = _overflow.Count > 0 || _hiddenCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- lista com busca (+N) ----------

    private void OpenPopup()
    {
        _search.Text = "";
        FillList("");
        _popup.IsOpen = true;
        _ = Dispatcher.InvokeAsync(() => { Keyboard.Focus(_search); }, DispatcherPriority.Input);
    }

    private static bool Matches(string name, string filter) =>
        string.IsNullOrWhiteSpace(filter)
        || CultureInfo.CurrentCulture.CompareInfo.IndexOf(name, filter.Trim(), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    /// <summary>As tomadas que a busca encontra: fixadas, outras e ocultas, cada grupo na ordem do cadastro.</summary>
    private (List<PlugConfig> Pinned, List<PlugConfig> Others, List<PlugConfig> Hidden) Find(string filter)
    {
        var matches = SourceViews.ChipOrder(_plugs).Where(p => Matches(p.Name, filter)).ToList();
        var hidden = SourceViews.HiddenPlugs(_plugs).Where(p => Matches(p.Name, filter)).ToList();
        return (matches.Where(p => p.Pinned).ToList(), matches.Where(p => !p.Pinned).ToList(), hidden);
    }

    private void FillList(string filter)
    {
        _list.Children.Clear();
        var (pinned, others, hidden) = Find(filter);
        if (pinned.Count > 0)
        {
            AddSection("Fixadas");
            foreach (var plug in pinned) AddRow(plug);
        }

        if (others.Count > 0)
        {
            AddSection("Todas as tomadas");
            foreach (var plug in others) AddRow(plug);
        }

        if (hidden.Count > 0)
        {
            AddSection("Ocultas");
            foreach (var plug in hidden) AddHiddenRow(plug);
        }

        if (pinned.Count == 0 && others.Count == 0 && hidden.Count == 0)
        {
            var none = new TextBlock { Text = "Nenhuma tomada encontrada", FontSize = 12, Margin = new Thickness(6, 6, 6, 6) };
            none.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            _list.Children.Add(none);
        }
    }

    private void AddSection(string title)
    {
        var text = new TextBlock { Text = title, FontSize = 11, Margin = new Thickness(6, 8, 0, 3) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        _list.Children.Add(text);
    }

    private void AddRow(PlugConfig plug)
    {
        var online = IsOnline(plug.Id);
        var dot = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, online ? "BarMea" : "DotNoneStroke");

        var name = new TextBlock { Text = plug.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var watts = new TextBlock
        {
            Text = online && _status.TryGetValue(plug.Id, out var st) && st.Watts is { } w ? Fmt.F(w, "0") + " W" : "sem sinal",
            FontSize = 12, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
        };
        watts.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(dot, 0);
        SetColumn(name, 1);
        SetColumn(watts, 2);
        grid.Children.Add(dot);
        grid.Children.Add(name);
        grid.Children.Add(watts);
        if (plug.Pinned)
        {
            var pin = new TextBlock
            {
                Text = "\uE840", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12,
                Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
            };
            pin.SetResourceReference(TextBlock.ForegroundProperty, "BarMea");
            SetColumn(pin, 3);
            grid.Children.Add(pin);
        }

        var row = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 7, 8, 7), Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = grid };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "BgSub");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) =>
        {
            _popup.IsOpen = false;
            Request(plug.Id);
        };
        _list.Children.Add(row);
    }

    /// <summary>Linha de uma tomada oculta: esmaecida, com "Mostrar" para ela voltar à linha.</summary>
    private void AddHiddenRow(PlugConfig plug)
    {
        var name = new TextBlock { Text = plug.Name, FontSize = 13, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var show = new TextBlock { Text = "Mostrar", FontSize = 12, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        show.SetResourceReference(TextBlock.ForegroundProperty, "AccentText");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(name, 0);
        SetColumn(show, 1);
        grid.Children.Add(name);
        grid.Children.Add(show);

        var row = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 7, 8, 7), Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = grid };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "BgSub");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) =>
        {
            _popup.IsOpen = false;
            ShowRequested?.Invoke(plug.Id);
        };
        _list.Children.Add(row);
    }

    // ---------- consultas e atalhos (usados também pelo autoteste) ----------

    internal bool IsOnline(string id) => _status.TryGetValue(id, out var st) && st.Online;

    internal IReadOnlyList<string> ChipTitles() => _shown.Select(e => e.Title).ToList();

    internal IReadOnlyList<string> VisibleChipIds() => _shown.Select(e => e.Id).ToList();

    internal IReadOnlyList<string> OverflowIds() => _overflow.Select(e => e.Id).ToList();

    internal string MoreLabel => _more.Visibility == Visibility.Visible ? _moreText.Text : "";

    internal string? SelectedChipId() => _entries.FirstOrDefault(e => e.Id == _selectedId)?.Id;

    /// <summary>Os ids que a lista do +N mostraria para esta busca (fora as ocultas), na ordem em que aparecem.</summary>
    internal IReadOnlyList<string> PopupIds(string filter)
    {
        var (pinned, others, _) = Find(filter);
        return pinned.Concat(others).Select(p => p.Id).ToList();
    }

    /// <summary>Os ids das tomadas ocultas que a lista mostraria para esta busca.</summary>
    internal IReadOnlyList<string> PopupHiddenIds(string filter) => Find(filter).Hidden.Select(p => p.Id).ToList();

    /// <summary>Os textos do menu do botão direito desta tomada, na ordem.</summary>
    internal IReadOnlyList<string> MenuLabels(string id)
    {
        var plug = _plugs.FirstOrDefault(p => p.Id == id);
        return plug is null ? Array.Empty<string>() : BuildMenu(plug).Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? "").ToList();
    }

    /// <summary>Aciona um item do menu do botão direito sem abrir o menu.</summary>
    internal void RunMenuItem(string id, string header)
    {
        var plug = _plugs.FirstOrDefault(p => p.Id == id);
        if (plug is null) return;
        var item = BuildMenu(plug).Items.OfType<MenuItem>().FirstOrDefault(m => m.Header?.ToString() == header);
        item?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    internal void SimulateClick(string id) => Request(id);

    internal void SimulateDoubleClick(string id)
    {
        if (_entries.Any(e => e.Id == id && e.Plug is not null)) SettingsRequested?.Invoke(id);
    }

    internal void SimulatePinClick(string id)
    {
        var plug = _plugs.FirstOrDefault(p => p.Id == id);
        if (plug is not null) PinRequested?.Invoke(id, !plug.Pinned);
    }

    internal void SimulateRename(string id, string text)
    {
        var plug = _plugs.FirstOrDefault(p => p.Id == id);
        if (plug is not null) CommitRename(plug, text);
    }

    internal void SimulateHover(string id, bool hover)
    {
        var entry = _entries.FirstOrDefault(e => e.Id == id);
        if (entry is not null) SetHover(entry, hover);
    }

    internal double ChipWidth(string id)
    {
        var entry = _entries.FirstOrDefault(e => e.Id == id);
        if (entry is null) return 0;
        entry.Chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return entry.Chip.DesiredSize.Width;
    }

    internal bool PinSlotInteractive(string id) => _entries.FirstOrDefault(e => e.Id == id)?.PinSlot is { IsHitTestVisible: true };
}
