using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Dsp2.Core;

namespace Dsp2.Studio;

/// <summary>Colours, fonts and small widget factories (dark theme as in the Python Studio).</summary>
public static class Ui
{
    public static readonly Brush Bg = B("#15171c"), PanelBg = B("#1d2027"), Panel2 = B("#262a33"), LineBr = B("#323844"),
        Fg = B("#e6e9ef"), Muted = B("#8b94a7"), Accent = B("#3fa7ff"), Ok = B("#3ccf8e"), Warn = B("#ffb547"),
        Err = B("#ff5c6c"), ModBg = B("#3a3020"), GridBr = B("#252a33"), Zero = B("#3a4150"), Chip = B("#232833");

    public static readonly Brush[] OutColors =
        new[] { "#3fa7ff", "#ff7a59", "#3ccf8e", "#ffb547", "#b18cff", "#ff5c9a",
         "#5ad1e6", "#c7d36b", "#ff9f43", "#7b8cff", "#e86bd8", "#9be15d" }.Select(B).ToArray();

    public static Brush TypeColor(FilterType? t) => t switch
    {
        FilterType.HighPass => B("#3fa7ff"), FilterType.HpLike => B("#5ad1e6"), FilterType.LowPass => B("#ff9f43"),
        FilterType.PeakEq => B("#3ccf8e"), FilterType.BandPass => B("#b18cff"),
        FilterType.Identity or FilterType.Constant => B("#5d6475"), FilterType.Empty => B("#3a3f4b"),
        null => B("#8b6cff"),                    // delay parameters (mod)
        _ => B("#ff5c9a"),
    };

    public static readonly FontFamily Mono = new("Consolas");
    public const double FontS = 11, FontB = 13;

    public static SolidColorBrush B(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public static T Tip<T>(this T e, string text) where T : FrameworkElement
    {
        e.ToolTip = text;
        ToolTipService.SetInitialShowDelay(e, 500);
        ToolTipService.SetShowDuration(e, 30000);
        return e;
    }

    public static TextBlock Text(string text, Brush? fg = null, double size = 13, bool bold = false, bool wrap = false)
        => new()
        {
            Text = text, Foreground = fg ?? Fg, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };

    public static TextBlock Note(string text) => Text(text, Muted, FontS, wrap: true);
    public static TextBlock Head(string text) => Text(text, Fg, FontB, bold: true);

    public static Button Btn(string text, Action click, string? style = null, string? tip = null)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0) };
        if (style != null) b.Style = (Style)Application.Current.FindResource(style);
        b.Click += (_, _) => click();
        if (tip != null) b.Tip(tip);
        return b;
    }

    public static StackPanel Row(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    public static T M<T>(this T e, double l, double t = 0, double r = 0, double b = 0) where T : FrameworkElement
    {
        e.Margin = new Thickness(l, t, r, b);
        return e;
    }

    public static TextBox Entry(string text = "", double width = 70) => new() { Text = text, Width = width };

    public static ComboBox Combo(IEnumerable<string> items, int selected = 0, double width = 80, bool editable = false)
    {
        var c = new ComboBox { Width = width, IsEditable = editable };
        foreach (var i in items) c.Items.Add(i);
        if (c.Items.Count > selected && selected >= 0) c.SelectedIndex = selected;
        return c;
    }

    public static Border Pad(UIElement child, double pad = 8, Brush? bg = null)
        => new() { Child = child, Padding = new Thickness(pad), Background = bg ?? PanelBg };

    public static double ParseD(string s) => double.Parse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>Python int(s, 0): decimal, 0x hex, 0o, 0b.</summary>
    public static int ParseInt0(string s)
    {
        s = s.Trim();
        bool neg = s.StartsWith('-');
        if (neg || s.StartsWith('+')) s = s[1..];
        int v = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt32(s[2..], 16)
              : s.StartsWith("0b", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt32(s[2..], 2)
              : s.StartsWith("0o", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt32(s[2..], 8)
              : int.Parse(s, CultureInfo.InvariantCulture);
        return neg ? -v : v;
    }
}

/// <summary>Number formats of the Python Studio.</summary>
public static class Fmt
{
    static readonly CultureInfo C = CultureInfo.InvariantCulture;

    public static string F(double v, int d, bool plus = false)
    {
        if (double.IsNaN(v)) return "nan";
        if (double.IsInfinity(v)) return v > 0 ? (plus ? "+inf" : "inf") : "-inf";
        var s = Math.Abs(v).ToString("F" + d, C);
        return (double.IsNegative(v) ? "-" : plus ? "+" : "") + s;
    }

    /// <summary>dB with sign, without '-0.0'.</summary>
    public static string Db(double v) => F(Math.Round(v, 1, MidpointRounding.ToEven) + 0.0 == 0 ? 0.0 : Math.Round(v, 1, MidpointRounding.ToEven), 1, true);

    public static string G(double v) => PyJson.PyG(v);
    public static string Hx(int v, int width) => "0x" + v.ToString("x" + (width - 2), C);

    /// <summary>Python str.title().</summary>
    public static string Title(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        bool prevLetter = false;
        foreach (var ch in s)
        {
            sb.Append(prevLetter ? char.ToLowerInvariant(ch) : char.ToUpperInvariant(ch));
            prevLetter = char.IsLetter(ch);
        }
        return sb.ToString();
    }
}

/// <summary>One table row: cells plus row colours (yellow = changed, grey = dead path).</summary>
public sealed class Row
{
    public string Key { get; init; } = "";
    public string[] Cells { get; init; } = [];
    public Brush Background { get; init; } = Brushes.Transparent;
    public Brush Foreground { get; init; } = Ui.Fg;
    public string this[int i] => i < Cells.Length ? Cells[i] : "";
}

/// <summary>ListView + GridView table with keyed rows, selection keeping and cell hit testing.</summary>
public sealed class Table
{
    public ListView View { get; }
    readonly ObservableCollection<Row> _rows = new();
    public string[] ColumnIds { get; }
    readonly GridView _grid = new();
    readonly GridViewColumn[] _cols;
    readonly double[] _widths;

    public Table((string Id, string Title, double Width)[] cols, bool multi = false, int center = -1, params int[] centers)
    {
        ColumnIds = cols.Select(c => c.Id).ToArray();
        _widths = cols.Select(c => c.Width).ToArray();
        View = new ListView
        {
            ItemsSource = _rows, View = _grid,
            SelectionMode = multi ? SelectionMode.Extended : SelectionMode.Single,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(View, ScrollBarVisibility.Auto);
        var centered = new HashSet<int>(centers) { center };
        _cols = new GridViewColumn[cols.Length];
        for (int i = 0; i < cols.Length; i++)
        {
            var f = new FrameworkElementFactory(typeof(TextBlock));
            f.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding($"Cells[{i}]"));
            f.SetValue(TextBlock.TagProperty, i);
            f.SetValue(TextBlock.PaddingProperty, new Thickness(2, 0, 2, 0));
            if (centered.Contains(i)) f.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
            var col = new GridViewColumn
            {
                Header = cols[i].Title, Width = cols[i].Width,
                CellTemplate = new DataTemplate { VisualTree = f },
            };
            _cols[i] = col;
            _grid.Columns.Add(col);
        }
    }

    public void SetHeader(int i, string text) => _cols[i].Header = text;

    /// <summary>Hide (width 0) or show a column.</summary>
    public void ShowColumn(int i, bool show) => _cols[i].Width = show ? _widths[i] : 0;

    public IReadOnlyList<Row> Rows => _rows;

    public List<string> SelectedKeys => View.SelectedItems.Cast<Row>().Select(r => r.Key).ToList();
    public string? Selected => (View.SelectedItem as Row)?.Key;
    public int? SelectedInt => int.TryParse(Selected, out var v) ? v : null;

    public void Fill(IEnumerable<Row> rows)
    {
        var keep = SelectedKeys.ToHashSet();
        _rows.Clear();
        foreach (var r in rows) _rows.Add(r);
        foreach (var r in _rows.Where(r => keep.Contains(r.Key)))
            if (View.SelectionMode == SelectionMode.Single) View.SelectedItem = r;
            else View.SelectedItems.Add(r);
    }

    public void Select(string key, bool scroll = true)
    {
        var r = _rows.FirstOrDefault(x => x.Key == key);
        if (r == null) return;
        View.SelectedItem = r;
        if (scroll) View.ScrollIntoView(r);
    }

    /// <summary>Row key and column id under a mouse event (null if outside a cell).</summary>
    public (string Key, string Col)? HitCell(MouseEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        int? col = null;
        Row? row = null;
        while (d != null)
        {
            if (col == null && d is TextBlock { Tag: int c }) col = c;
            if (d is ListViewItem li) { row = li.DataContext as Row; break; }
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        if (row == null || col == null) return null;
        return (row.Key, ColumnIds[col.Value]);
    }

    public static Row R(string key, IEnumerable<string> cells, bool mod = false, bool dead = false, Brush? fg = null)
        => new()
        {
            Key = key, Cells = cells.ToArray(), Background = mod ? Ui.ModBg : Brushes.Transparent,
            Foreground = fg ?? (dead ? Ui.Muted : Ui.Fg),
        };
}

/// <summary>Logarithmic frequency plot on a canvas (port of Plot in dsp_studio.py).</summary>
public sealed class Plot
{
    public Canvas C { get; }
    public double Lo = 20, Hi = 20000, DbMin = -36, DbMax = 12, Step = 6;
    public Func<double, string> Label = v => Fmt.F(v, 0, true);
    public double Ml = 48, Mr = 16, Mt = 14, Mb = 28;

    public Plot(Canvas c) => C = c;

    public (double W, double H) Size => (Math.Max(C.ActualWidth, 200), Math.Max(C.ActualHeight, 120));
    public double X(double f) => Ml + (Size.W - Ml - Mr) * Math.Log(f / Lo) / Math.Log(Hi / Lo);

    public double Y(double db)
    {
        db = Math.Min(Math.Max(db, DbMin - 6), DbMax + 6);
        return Mt + (Size.H - Mt - Mb) * (DbMax - db) / (DbMax - DbMin);
    }

    public void Grid()
    {
        C.Children.Clear();
        var (w, h) = Size;
        Draw.Rect(C, Ml, Mt, w - Mr - Ml, h - Mb - Mt, Ui.PanelBg, Ui.LineBr);
        foreach (int f in new[] { 20, 30, 50, 100, 200, 300, 500, 1000, 2000, 3000, 5000, 10000, 20000 })
        {
            double x = X(f);
            bool major = f is 20 or 100 or 1000 or 10000 or 20000;
            Draw.Line(C, x, Mt, x, h - Mb, major ? Ui.LineBr : Ui.GridBr);
            if (f is 20 or 50 or 100 or 200 or 500 or 1000 or 2000 or 5000 or 10000 or 20000)
                Draw.Label(C, x, h - Mb + 12, f >= 1000 ? $"{f / 1000}k" : f.ToString(), Ui.Muted, Ui.FontS, 0.5);
        }
        for (double db = DbMax; db >= DbMin; db -= Step)
        {
            double y = Y(db);
            Draw.Line(C, Ml, y, w - Mr, y, db == 0 ? Ui.Zero : Ui.GridBr);
            Draw.Label(C, Ml - 6, y, Label(db), Ui.Muted, Ui.FontS, 1);
        }
    }

    public void Curve(IReadOnlyList<double> freqs, IReadOnlyList<double> dbs, Brush color, double width = 2, DoubleCollection? dash = null)
    {
        var pts = new PointCollection();
        for (int i = 0; i < Math.Min(freqs.Count, dbs.Count); i++)
            if (!double.IsNaN(dbs[i])) pts.Add(new Point(X(freqs[i]), Y(dbs[i])));
        if (pts.Count < 2) return;
        C.Children.Add(new Polyline
        {
            Points = pts, Stroke = color, StrokeThickness = width, StrokeDashArray = dash,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        });
    }
}

/// <summary>Canvas primitives.</summary>
public static class Draw
{
    public static Rectangle Rect(Canvas c, double x, double y, double w, double h, Brush? fill, Brush? stroke, double sw = 1)
    {
        var r = new Rectangle { Width = Math.Max(w, 0), Height = Math.Max(h, 0), Fill = fill, Stroke = stroke, StrokeThickness = sw };
        Canvas.SetLeft(r, x);
        Canvas.SetTop(r, y);
        c.Children.Add(r);
        return r;
    }

    public static Line Line(Canvas c, double x1, double y1, double x2, double y2, Brush stroke, double w = 1)
    {
        var l = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = stroke, StrokeThickness = w };
        c.Children.Add(l);
        return l;
    }

    /// <summary>Text anchored at (x, y): ax 0 = left, 0.5 = centre, 1 = right; vertically centred.</summary>
    public static TextBlock Label(Canvas c, double x, double y, string text, Brush fg, double size = 11, double ax = 0,
                                  bool bold = false, double maxWidth = 0, bool top = false)
    {
        var t = new TextBlock { Text = text, Foreground = fg, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        if (maxWidth > 0) { t.MaxWidth = maxWidth; t.TextWrapping = TextWrapping.Wrap; }
        t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(t, x - ax * t.DesiredSize.Width);
        Canvas.SetTop(t, top ? y : y - t.DesiredSize.Height / 2);
        c.Children.Add(t);
        return t;
    }

    public static void Arrow(Canvas c, double x1, double y, double x2, Brush stroke, double w = 2)
    {
        Line(c, x1, y, x2, y, stroke, w);
        c.Children.Add(new Polygon
        {
            Points = [new Point(x2, y), new Point(x2 - 8, y - 4), new Point(x2 - 8, y + 4)], Fill = stroke,
        });
    }
}

/// <summary>Dark message and input dialogs.</summary>
public static class Dialogs
{
    static Window Make(Window? owner, string title, UIElement body, out StackPanel buttons, double width = 520)
    {
        var w = new Window
        {
            Title = title, Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Background = Ui.PanelBg, ShowInTaskbar = false,
        };
        if (owner is { IsLoaded: true }) w.Owner = owner;
        buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(body);
        root.Children.Add(buttons);
        w.Content = root;
        return w;
    }

    static UIElement Message(string text, Brush? accent)
    {
        var tb = Ui.Text(text, Ui.Fg, 13, wrap: true);
        tb.MaxWidth = 480;
        if (accent == null) return tb;
        var g = new DockPanel();
        var bar = new Border { Width = 4, Background = accent, Margin = new Thickness(0, 0, 12, 0) };
        DockPanel.SetDock(bar, Dock.Left);
        g.Children.Add(bar);
        g.Children.Add(tb);
        return g;
    }

    static bool Show(Window? owner, string title, string text, Brush? accent, string ok, string? cancel)
    {
        var w = Make(owner, title, Message(text, accent), out var bar);
        bool result = false;
        var bOk = Ui.Btn(ok, () => { result = true; w.Close(); }, "Accent");
        bOk.IsDefault = true;
        bar.Children.Add(bOk);
        if (cancel != null)
        {
            var bc = Ui.Btn(cancel, () => w.Close());
            bc.IsCancel = true;
            bc.Margin = new Thickness(0);
            bar.Children.Add(bc);
        }
        w.ShowDialog();
        return result;
    }

    /// <summary>The dialog window without showing it (screenshots in --shots mode).</summary>
    public static Window Preview(string title, string text, bool warn, string ok = "Yes", string? cancel = "No")
    {
        var w = Make(null, title, Message(text, warn ? Ui.Warn : null), out var bar);
        bar.Children.Add(Ui.Btn(ok, () => w.Close(), "Accent"));
        if (cancel != null) { var bc = Ui.Btn(cancel, () => w.Close()); bc.Margin = new Thickness(0); bar.Children.Add(bc); }
        return w;
    }

    public static void Info(Window? owner, string title, string text) => Show(owner, title, text, null, "OK", null);
    public static void Error(Window? owner, string title, string text) => Show(owner, title, text, Ui.Err, "OK", null);
    public static bool Ask(Window? owner, string title, string text, bool warn = false)
        => Show(owner, title, text, warn ? Ui.Warn : null, "Yes", "No");

    /// <summary>Choose one entry; returns its index or null.</summary>
    public static int? Choose(Window? owner, string title, IReadOnlyList<string> options, int current = -1)
    {
        var box = Ui.Combo(options, current, 360);
        var body = new StackPanel();
        body.Children.Add(Ui.Head(title));
        body.Children.Add(box.M(0, 8));
        var w = Make(owner, title, body, out var bar, 420);
        int? result = null;
        var ok = Ui.Btn("Apply", () => { if (box.SelectedIndex >= 0) result = box.SelectedIndex; w.Close(); }, "Accent");
        ok.IsDefault = true;
        bar.Children.Add(ok);
        bar.Children.Add(Ui.Btn("Cancel", () => w.Close()).M(0));
        w.ShowDialog();
        return result;
    }

    /// <summary>Text input; returns the text or null.</summary>
    public static string? Input(Window? owner, string title, string prompt, string value, bool mono = false, double width = 420)
    {
        var tb = new TextBox { Text = value, Width = width - 40 };
        if (mono) tb.FontFamily = Ui.Mono;
        var body = new StackPanel();
        body.Children.Add(Ui.Text(prompt, Ui.Fg, 13, wrap: true));
        body.Children.Add(tb.M(0, 8));
        var w = Make(owner, title, body, out var bar, width);
        string? result = null;
        var ok = Ui.Btn("Apply", () => { result = tb.Text; w.Close(); }, "Accent");
        ok.IsDefault = true;
        bar.Children.Add(ok);
        var c = Ui.Btn("Cancel", () => w.Close()).M(0);
        c.IsCancel = true;
        bar.Children.Add(c);
        w.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };
        w.ShowDialog();
        return result;
    }

    /// <summary>Custom dialog: body plus buttons; the body builder gets a close action.</summary>
    public static Window Custom(Window? owner, string title, UIElement body, out StackPanel buttons, double width = 560)
        => Make(owner, title, body, out buttons, width);
}
