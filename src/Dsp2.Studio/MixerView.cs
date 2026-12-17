using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Dsp2.Core;
using static Dsp2.Studio.Ui;

namespace Dsp2.Studio;

/// <summary>V2 overview: one strip per output (input, mute, polarity, volume, crossover, EQ, delay),
/// the filter chain of the selected output with drag and drop, and the frequency response.</summary>
public sealed partial class MainWindow
{
    sealed class Strip
    {
        public int K;
        public Border Row = null!;
        public TextBlock Name = null!;
        public readonly List<(Border Cell, Ellipse Dot, int Pool)> In = new();
        public Button Mute = null!, Inv = null!, Hp = null!, Lp = null!, Eq = null!, Rear = null!;
        public Slider Vol = null!;
        public TextBlock VolText = null!;
        public TextBox Delay = null!;
    }

    readonly List<Strip> strips = new();
    int selOut;
    bool _suppressMix;
    readonly Dictionary<int, byte[]> _muteStore = new();      // record -> numerator before mute
    Canvas mixPlot = null!;
    Plot mixP = null!;
    WrapPanel sumBar = null!;
    readonly SortedSet<int> sumOuts = new();                  // outputs in the "Sum" curve
    bool sumDelay = true;                                     // sum curve includes the delays
    Button sumDelayBtn = null!;
    WrapPanel chainPanel = null!, freePanel = null!;
    TextBlock chainTitle = null!, chainNote = null!;
    Border trash = null!;
    Point _dragStart;
    int? _dragN;

    static readonly double[] StripCols = [6, 190, 34, 34, 34, 34, 34, 34, 54, 54, 170, 64, 160, 160, 74, 96];
    IEnumerable<int> ReservedRecs => Has("delay2") ? DelayMod.ReservedRecords : [];

    // ---------------------------------------------------------------- build --
    void BuildMixer()
    {
        var grid = new Grid();
        foreach (var w in StripCols) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        void Put(UIElement e, int r, int c, int span = 1)
        {
            while (grid.RowDefinitions.Count <= r) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(e, r); Grid.SetColumn(e, c); Grid.SetColumnSpan(e, span);
            grid.Children.Add(e);
        }
        TextBlock H(string t, string tip) { var x = Text(t, Muted, FontS).Tip(tip); x.HorizontalAlignment = HorizontalAlignment.Center; return x; }
        Put(H("Output", "Click a row to show its filters below.").M(8, 0, 0, 0), 0, 1);
        ((TextBlock)grid.Children[^1]).HorizontalAlignment = HorizontalAlignment.Left;
        Put(H("Input", "Which input signal this output plays. One input per output (the DSP does not mix)."), 0, 2, 6);
        for (int i = 0; i < Mixer.Inputs.Length; i++) Put(H(Mixer.Inputs[i].Short, Mixer.Inputs[i].Name), 1, 2 + i);
        Put(H("Mute", "Silences the output (the coefficients are kept and restored on unmute)."), 1, 8);
        Put(H("Invert", "Polarity: flips the sign of the output (phase 180°)."), 1, 9);
        Put(H("Volume", "Output level at the converter, 0 to -60 dB (-60 = off)."), 1, 10, 2);
        Put(H("High-pass", "Low cut. Click to choose the crossover type and frequency."), 1, 12);
        Put(H("Low-pass", "High cut. Click to choose the crossover type and frequency."), 1, 13);
        Put(H("EQ", "Number of other filters (equaliser bands) on this output."), 1, 14);
        Put(H("Delay", "Mod firmware: fine delay of this output in ms. BMW firmware: rear delay on/off."), 1, 15);

        for (int k = 0; k < Bank.NOut; k++)
        {
            var s = new Strip { K = k };
            int r = k + 2;
            s.Row = new Border { CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 1, 0, 1), Background = Brushes.Transparent, AllowDrop = true };
            int kk = k;
            s.Row.MouseLeftButtonDown += (_, _) => SelectOut(kk);
            s.Row.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent("bq") ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
            s.Row.Drop += (_, e) => { if (e.Data.GetData("bq") is int n) DropRecord(n, kk, int.MaxValue); e.Handled = true; };
            Put(s.Row, r, 0, StripCols.Length + 1);
            Put(new Rectangle { Fill = OutColors[k], Width = 4, Height = 22, RadiusX = 2, RadiusY = 2, IsHitTestVisible = false }, r, 0);
            s.Name = Text($"Output {k}");
            s.Name.Margin = new Thickness(8, 0, 0, 0);
            s.Name.VerticalAlignment = VerticalAlignment.Center;
            s.Name.IsHitTestVisible = false;
            Put(s.Name, r, 1);
            foreach (var (pool, sh, name) in Mixer.Inputs)
            {
                var dot = new Ellipse { Width = 12, Height = 12, StrokeThickness = 1.5, IsHitTestVisible = false };
                var cell = new Border { Child = dot, Background = Brushes.Transparent, Height = 26, Cursor = Cursors.Hand, ToolTip = $"Play {name}" };
                int p = pool;
                cell.MouseLeftButtonDown += (_, e) => { SetInput(kk, p); e.Handled = true; };
                s.In.Add((cell, dot, pool));
                Put(cell, r, 2 + s.In.Count - 1);
            }
            s.Mute = SmallToggle("M", () => ToggleMute2(kk));
            s.Inv = SmallToggle("Ø", () => ToggleInvert(kk));
            Put(s.Mute, r, 8);
            Put(s.Inv, r, 9);
            s.Vol = new Slider { Minimum = -60, Maximum = 0, SmallChange = 1, LargeChange = 3, TickFrequency = 1, IsSnapToTickEnabled = true,
                                 VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
            s.Vol.ValueChanged += (_, e) => VolumeChanged(kk, e.NewValue);
            s.Vol.PreviewMouseUp += (_, _) => VolumeDone(kk);
            s.Vol.KeyUp += (_, _) => VolumeDone(kk);
            s.VolText = Text("", Fg, FontS);
            s.VolText.VerticalAlignment = VerticalAlignment.Center;
            Put(s.Vol, r, 10);
            Put(s.VolText, r, 11);
            s.Hp = StripButton(() => EditCrossover(kk, true));
            s.Lp = StripButton(() => EditCrossover(kk, false));
            s.Eq = StripButton(() => SelectOut(kk));
            Put(s.Hp, r, 12);
            Put(s.Lp, r, 13);
            Put(s.Eq, r, 14);
            s.Delay = Entry("0", 70);
            s.Delay.VerticalAlignment = VerticalAlignment.Center;
            s.Delay.Margin = new Thickness(6, 0, 6, 0);
            s.Delay.KeyDown += (_, e) => { if (e.Key == Key.Enter) DelayEdited(kk); };
            s.Delay.LostKeyboardFocus += (_, _) => DelayEdited(kk);
            s.Rear = SmallToggle("rear", () => ToggleHeckdelay(kk));
            s.Rear.Width = 76;
            var dcell = new Grid();
            dcell.Children.Add(s.Delay);
            dcell.Children.Add(s.Rear);
            Put(dcell, r, 15);
            strips.Add(s);
        }
        var stripBox = new Border { Child = grid, Background = PanelBg, CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 6, 6, 6) };

        // chain editor
        chainTitle = Head("Filters");
        chainNote = Note("Drag a filter to change the order, onto another output row to move it there, or onto Remove. Double-click to edit.");
        chainPanel = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        freePanel = new WrapPanel { AllowDrop = true, Background = Brushes.Transparent, MinHeight = 34 };
        freePanel.DragOver += (_, e) => { e.Effects = DragDropEffects.Move; e.Handled = true; };
        freePanel.Drop += (_, e) => { if (e.Data.GetData("bq") is int n) RemoveRecord(n); e.Handled = true; };
        trash = new Border
        {
            Child = Text("Remove", Muted, FontS), Padding = new Thickness(14, 8, 14, 8), BorderBrush = LineBr, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4), AllowDrop = true, Background = Brushes.Transparent, Margin = new Thickness(0, 0, 8, 0),
        };
        trash.DragEnter += (_, _) => trash.BorderBrush = Err;
        trash.DragLeave += (_, _) => trash.BorderBrush = LineBr;
        trash.DragOver += (_, e) => { e.Effects = DragDropEffects.Move; e.Handled = true; };
        trash.Drop += (_, e) => { trash.BorderBrush = LineBr; if (e.Data.GetData("bq") is int n) RemoveRecord(n); e.Handled = true; };
        var addEq = Btn("+ EQ band", AddEqBand, "Accent", "Adds a neutral peak filter at the end of this output and opens the editor.");
        busyControls.Add(addEq);
        var copy = Btn("Copy to…", () => CopyDialog(selOut)?.ShowDialog(), null,
                       "Copies this output's filters (and optionally volume and delay) onto another output, e.g. left → right.");
        copy.Margin = new Thickness(0, 0, 8, 0);
        copy.VerticalAlignment = VerticalAlignment.Top;
        busyControls.Add(copy);
        // grid, not a horizontal row: the free list gets the remaining width and wraps
        var tools = new Grid();
        var freeLabel = Text("Free:", Muted, FontS).M(6, 0, 6, 0);
        freeLabel.VerticalAlignment = VerticalAlignment.Top;
        freeLabel.Margin = new Thickness(6, 8, 6, 0);
        addEq.VerticalAlignment = trash.VerticalAlignment = VerticalAlignment.Top;
        UIElement[] cells = [addEq, copy, trash, freeLabel, freePanel];
        for (int c = 0; c < cells.Length; c++)
        {
            tools.ColumnDefinitions.Add(new ColumnDefinition { Width = c < cells.Length - 1 ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(cells[c], c);
            tools.Children.Add(cells[c]);
        }
        var left = new StackPanel();
        left.Children.Add(chainTitle);
        left.Children.Add(chainNote);
        left.Children.Add(chainPanel);
        left.Children.Add(tools.M(0, 12, 0, 0));
        var leftBox = new Border { Child = left, Background = PanelBg, CornerRadius = new CornerRadius(6), Padding = new Thickness(12), Margin = new Thickness(0, 0, 8, 0) };

        mixPlot = new Canvas { Background = PanelBg, ClipToBounds = true, MinHeight = 180 };
        mixP = new Plot(mixPlot) { DbMin = -30, DbMax = 6 };
        mixPlot.SizeChanged += (_, _) => DrawMixPlot();

        var bottom = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(11, GridUnitType.Star) });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(9, GridUnitType.Star) });
        bottom.Children.Add(leftBox);
        sumBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var plotBox = new DockPanel();
        DockPanel.SetDock(sumBar, Dock.Top);
        plotBox.Children.Add(sumBar);
        plotBox.Children.Add(mixPlot);
        Grid.SetColumn(plotBox, 1);
        bottom.Children.Add(plotBox);
        BuildSumBar();

        var dp = new DockPanel();
        DockPanel.SetDock(stripBox, Dock.Top);
        dp.Children.Add(stripBox);
        dp.Children.Add(bottom);
        AddTab("Overview", Pad(dp));
    }

    static Button SmallToggle(string text, Action a)
    {
        var b = Btn(text, a);
        b.Margin = new Thickness(5, 2, 5, 2);
        b.Padding = new Thickness(0, 2, 0, 2);
        b.FontSize = FontS;
        return b;
    }

    static Button StripButton(Action a)
    {
        var b = Btn("", a);
        b.Margin = new Thickness(3, 2, 3, 2);
        b.Padding = new Thickness(6, 2, 6, 2);
        b.FontSize = FontS;
        b.HorizontalContentAlignment = HorizontalAlignment.Left;
        return b;
    }

    // -------------------------------------------------------------- refresh --
    void RefreshMixer()
    {
        if (strips.Count == 0) return;
        _suppressMix = true;
        bool bank = HaveBank;
        var graph = bank ? Bank.SignalGraph(Blocks) : null;
        var dac = bank ? Bank.DacLevels(Blocks).ToDictionary(d => d.K) : null;
        var delay = bank && Has("delay2") ? DelayMod.State(Blocks) : null;
        bool rear = Has("rear_delay"), d2 = Has("delay2");
        foreach (var s in strips)
        {
            int k = s.K;
            s.Name.Text = OutName(k);
            bool sel = k == selOut;
            s.Row.Background = sel ? Panel2 : Brushes.Transparent;
            s.Row.BorderBrush = sel ? OutColors[k] : null;
            s.Row.BorderThickness = new Thickness(sel ? 1 : 0);
            var o = graph?[k];
            bool silent = o == null || o.Source.IsNull || o.Source.Kind == SourceKind.Loop;
            s.Name.Foreground = silent ? Muted : Fg;
            int input = bank ? Mixer.InputOf(Blocks, k) : -1;
            foreach (var (cell, dot, pool) in s.In)
            {
                bool on = pool == input;
                dot.Fill = on ? OutColors[k] : Brushes.Transparent;
                dot.Stroke = on ? OutColors[k] : Zero;
            }
            bool muted = bank && Bank.IsOutputMuted(Blocks, k);
            Toggle(s.Mute, muted, Err);
            Toggle(s.Inv, bank && Mixer.IsInverted(Blocks, k), Warn);
            if (dac != null && dac.TryGetValue(k, out var d))
            {
                s.Vol.Value = -Math.Min(d.Db, Bank.DacMaxDb);
                s.VolText.Text = VolLabel(s.Vol.Value);
            }
            foreach (var c in new UIElement[] { s.Mute, s.Inv, s.Vol, s.Hp, s.Lp, s.Eq, s.Delay, s.Rear }) c.IsEnabled = bank && !Busy;
            if (bank && !silent)
            {
                var hp = Crossover.Find(Blocks, k, true, Fs);
                var lp = Crossover.Find(Blocks, k, false, Fs);
                s.Hp.Content = hp.Text;
                s.Lp.Content = lp.Text;
                s.Hp.Foreground = hp.Members.Count > 0 ? Fg : Muted;
                s.Lp.Foreground = lp.Members.Count > 0 ? Fg : Muted;
                var xo = hp.Members.Concat(lp.Members).ToHashSet();
                int eq = o!.Chain.Count(n => !xo.Contains(n));
                s.Eq.Content = eq == 0 ? "–" : $"{eq} band{(eq == 1 ? "" : "s")}";
            }
            else
            {
                s.Hp.Content = s.Lp.Content = s.Eq.Content = "";
                s.Hp.IsEnabled = s.Lp.IsEnabled = false;
            }
            s.Delay.Visibility = d2 ? Visibility.Visible : Visibility.Collapsed;
            s.Rear.Visibility = rear && !d2 ? Visibility.Visible : Visibility.Collapsed;
            if (d2) s.Delay.Text = delay is { Complete: true } ? Fmt.F(DelayMod.Ms(delay.Fine[k]), 3) : "0";
            if (rear && bank)
            {
                bool on = Timing.OutputHeckdelay(Blocks, k) == true;
                Toggle(s.Rear, on, Accent);
                s.Rear.Content = on && Timing.RearDelay(Blocks, Fs) is { } rd ? $"{Fmt.F(rd.Ms, 2)} ms" : "off";
                s.Rear.ToolTip = "Rear delay (one value for all ticked outputs, set in Expert › Timing). Click to switch this output on or off.";
            }
        }
        _suppressMix = false;
        RefreshSumBar();
        RefreshChain();
        DrawMixPlot();
    }

    static void Toggle(Button b, bool on, Brush color)
    {
        b.Background = on ? color : null;
        b.Foreground = on ? Bg : null;
        if (!on) { b.ClearValue(BackgroundProperty); b.ClearValue(ForegroundProperty); }
    }

    void SelectOut(int k)
    {
        selOut = k;
        foreach (var s in strips)
        {
            bool sel = s.K == k;
            s.Row.Background = sel ? Panel2 : Brushes.Transparent;
            s.Row.BorderBrush = sel ? OutColors[s.K] : null;
            s.Row.BorderThickness = new Thickness(sel ? 1 : 0);
        }
        RefreshChain();
        DrawMixPlot();
    }

    // ----------------------------------------------------------- chain view --
    void RefreshChain()
    {
        chainPanel.Children.Clear();
        freePanel.Children.Clear();
        chainTitle.Text = $"Filters · {OutName(selOut)}";
        if (!HaveBank) { chainNote.Text = "Load a file or read the device."; return; }
        chainNote.Text = "Drag a filter to change the order, onto another output row to move it there, or onto Remove. Double-click to edit.";
        var o = Bank.SignalGraph(Blocks)[selOut];
        var rows = Rows().ToDictionary(r => r.N);
        var hp = Crossover.Find(Blocks, selOut, true, Fs).Members.ToHashSet();
        var lp = Crossover.Find(Blocks, selOut, false, Fs).Members.ToHashSet();
        string Role(int n) => hp.Contains(n) ? "high-pass" : lp.Contains(n) ? "low-pass" : "EQ";
        var src = Mixer.Inputs.FirstOrDefault(i => i.Pool == Mixer.InputOf(Blocks, selOut));
        chainPanel.Children.Add(Pill(src.Short ?? "–", src.Name ?? "no input", OutColors[selOut]));
        if (o.Source.IsSum)
        {
            foreach (var t in Bank.DecodeTailFilters(Blocks, Fs).Take(6))
            {
                var f = rows[t.N];
                chainPanel.Children.Add(Arrow());
                chainPanel.Children.Add(Chip(t.N, f, "both subs", fixedPlace: true));
            }
        }
        int i = 0;
        chainPanel.Children.Add(Gap(0));
        foreach (int n in o.Chain)
        {
            chainPanel.Children.Add(Chip(n, rows[n], Role(n), fixedPlace: false));
            chainPanel.Children.Add(Gap(++i));
        }
        chainPanel.Children.Add(Pill("OUT", OutName(selOut), OutColors[selOut]));
        foreach (int n in Mixer.Free(Blocks, ReservedRecs))
            freePanel.Children.Add(Chip(n, rows[n], "free", fixedPlace: false, small: true));
        if (freePanel.Children.Count == 0) freePanel.Children.Add(Text("none", Muted, FontS).M(0, 8, 0, 0));
    }

    static TextBlock Arrow() => new() { Text = "→", Foreground = Muted, Margin = new Thickness(4, 10, 4, 0) };

    static Border Pill(string text, string tip, Brush color) => new()
    {
        Child = Text(text, Bg, FontS, bold: true), Background = color, CornerRadius = new CornerRadius(12),
        Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 2, 0, 2), ToolTip = tip, VerticalAlignment = VerticalAlignment.Center,
    };

    Border Gap(int index)
    {
        var bar = new Border { Width = 3, Height = 34, Background = Brushes.Transparent, CornerRadius = new CornerRadius(2), IsHitTestVisible = false };
        var g = new Border { Width = 22, Height = 44, Background = Brushes.Transparent, AllowDrop = true, Child = bar };
        g.DragEnter += (_, _) => bar.Background = Accent;
        g.DragLeave += (_, _) => bar.Background = Brushes.Transparent;
        g.DragOver += (_, e) => { e.Effects = DragDropEffects.Move; e.Handled = true; };
        g.Drop += (_, e) => { bar.Background = Brushes.Transparent; if (e.Data.GetData("bq") is int n) DropRecord(n, selOut, index); e.Handled = true; };
        var a = new Grid();
        a.Children.Add(new TextBlock { Text = "→", Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false });
        a.Children.Add(g);
        return new Border { Child = a };
    }

    Border Chip(int n, FRow f, string role, bool fixedPlace, bool small = false)
    {
        bool muted = n < Bank.NRec && Bank.Peek(Blocks, Bank.RecordCoeffOffset(n), 9).All(b => b == 0) && f.Type != FilterType.Empty;
        var label = muted ? "muted" : small ? $"bq{n} · {f.Short}" : f.Short;
        var sp = new StackPanel();
        sp.Children.Add(Text(label, Fg, small ? FontS : 12, bold: true));
        if (!small) sp.Children.Add(Text($"{(n < Bank.NRec ? $"bq{n}" : "bass path")} · {role}", Muted, 10));
        var chip = new Border
        {
            Child = sp, Background = Chip2, BorderBrush = TypeColor(f.Type), CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(fixedPlace ? 1 : 3, 1, 1, 1), Padding = new Thickness(8, small ? 3 : 5, 10, small ? 3 : 5),
            Margin = new Thickness(0, 2, small ? 6 : 0, 2), Cursor = fixedPlace ? Cursors.Arrow : Cursors.SizeAll, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"{(n < Bank.NRec ? $"bq{n}" : "Bass path filter")}: {f.TypeText}" +
                      (f.F0 is { } f0 && f0 > 0 ? $", {Fmt.F(f0, 1)} Hz" : "") + (f.Q is { } q && q > 0 ? $", Q {Fmt.F(q, 2)}" : "") +
                      (f.Type == FilterType.PeakEq ? $", {Fmt.F(f.Gain, 1, true)} dB" : "") +
                      (fixedPlace ? "\nFixed slot of the bass path (shared by both subwoofers): double-click to edit, drop onto Remove to set it to " +
                                    "pass-through. It cannot move or leave the chain; \"thru\" = unused slot." : "\nDrag to move, double-click to edit."),
        };
        if (fixedPlace) chip.BorderBrush = new SolidColorBrush(((SolidColorBrush)TypeColor(f.Type)).Color) { Opacity = 0.7 };
        chip.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { _dragN = null; OpenEditor(n); e.Handled = true; return; }
            _dragStart = e.GetPosition(this);
            _dragN = n;          // fixed bass path slots may only be dropped onto Remove (set to pass-through)
        };
        chip.MouseMove += (_, e) =>
        {
            if (_dragN != n || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(this) - _dragStart;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _dragN = null;
            if (!fixedPlace && Mixer.WhyFixed(Blocks, n) is { } why) { Dialogs.Info(this, "Move filter", why); return; }
            chip.Opacity = 0.4;
            DragDrop.DoDragDrop(chip, new DataObject("bq", n), DragDropEffects.Move);
            chip.Opacity = 1;
        };
        return chip;
    }

    static readonly Brush Chip2 = B("#232833");

    // --------------------------------------------------------------- edits --
    bool Edit(string title, Func<CodingData, string> change)
    {
        if (Busy || !NeedData()) return false;
        var trial = Blocks.Clone();
        string msg;
        try { msg = change(trial); }
        catch (ArgumentException e) { Dialogs.Error(this, title, e.Message); return false; }
        Blocks = trial;
        Log(msg);
        RefreshViews();
        return true;
    }

    void DropRecord(int n, int k, int index)
    {
        if (Busy) return;
        var trial = Blocks.Clone();
        try
        {
            int before = Bank.RecordOutputs(trial)[n].FirstOrDefault(-1);
            if (!Mixer.Move(trial, n, k, index)) return;
            Blocks = trial;
            Log(before < 0 ? $"bq{n} added to {OutName(k)}." : before == k ? $"bq{n} moved within {OutName(k)}." : $"bq{n} moved from {OutName(before)} to {OutName(k)}.");
        }
        catch (ArgumentException e) { Dialogs.Error(this, "Move filter", e.Message); return; }
        if (k != selOut) selOut = k;
        RefreshViews();
    }

    void RemoveRecord(int n)
    {
        if (n >= Bank.NRec)
        {
            // fixed slot of the bass path (part of the DSP program): cannot leave the chain, only pass the signal through
            if (Biquad.Analyse(Bank.FilterCoeffs(Blocks, n), Fs).Type == FilterType.Identity) return;
            Edit("Remove filter", cd => { Bank.BypassRecord(cd, n); return $"Bass path slot {n - Bank.NRec + 1} set to pass-through (both subwoofers)."; });
            return;
        }
        if (Bank.RecordOutputs(Blocks)[n].Count == 0) return;          // already free
        Edit("Remove filter", cd => { Mixer.Remove(cd, n); return $"bq{n} removed (now free, coefficients kept)."; });
    }

    void AddEqBand()
    {
        int n = -1;
        if (Edit("Add EQ band", cd => { n = Mixer.AddEq(cd, selOut, ReservedRecs, Fs); return $"bq{n} added to {OutName(selOut)} as EQ band."; }))
            OpenEditor(n);
    }

    void SetInput(int k, int pool)
    {
        if (!HaveBank || Mixer.InputOf(Blocks, k) == pool) { SelectOut(k); return; }
        selOut = k;
        Edit("Input", cd => { Mixer.SetInput(cd, k, pool); return $"{OutName(k)} plays {Mixer.Inputs.First(i => i.Pool == pool).Name}."; });
    }

    /// <summary>Outputs that only play a shared path (subwoofers on the bass path) have no filter of their own for
    /// mute/invert: explain, offer to append a free biquad as a neutral stage. null = cancelled.</summary>
    bool? NeedOwnStage(int k, string what)
    {
        if (!HaveBank) return false;
        bool missing = what == "Mute" ? !Bank.IsOutputMuted(Blocks, k) && Bank.MuteRecordFor(Blocks, k) == null : !Mixer.CanInvert(Blocks, k);
        if (!missing) return false;
        var free = Mixer.Free(Blocks, ReservedRecs);
        string why = Bank.SignalGraph(Blocks)[k].Source.IsSum
            ? "It plays only the bass path, whose filters are shared by both subwoofers."
            : "All filters in its path are shared with other outputs.";
        if (free.Count == 0)
        {
            Dialogs.Info(this, what, $"{OutName(k)} has no filter of its own for {what.ToLowerInvariant()}. {why}\n\n" +
                                     "No free biquad is left to add one. Remove a filter from another output first.");
            return null;
        }
        return Dialogs.Ask(this, what, $"{OutName(k)} has no filter of its own for {what.ToLowerInvariant()}. {why}\n\n" +
                                       $"Add a free biquad (bq{free[0]}) as a neutral stage at the end of this output and use it? " +
                                       "It passes the signal unchanged until muted or inverted; Remove takes it out again.")
            ? true : null;
    }

    void ToggleMute2(int k)
    {
        selOut = k;
        if (NeedOwnStage(k, "Mute") is not bool add) return;
        Edit("Mute", cd =>
        {
            string added = add ? $"bq{Mixer.AddOwnStage(cd, k, ReservedRecs)} added as own stage; " : "";
            if (Bank.IsOutputMuted(cd, k))
            {
                int n = Bank.MuteRecordFor(cd, k)!.Value;
                if (_muteStore.Remove(n, out var raw)) Bank.Poke(cd, Bank.RecordCoeffOffset(n), raw);
                else if (Bank.UnmuteOutput(cd, Baseline, k) == null || Bank.IsOutputMuted(cd, k))
                    throw new ArgumentException("The filter before muting is unknown (the data was loaded muted). Use Revert all or edit bq" + n + ".");
                return $"{OutName(k)} unmuted.";
            }
            int m = Bank.MuteRecordFor(cd, k) ?? throw new ArgumentException($"{OutName(k)} has no filter of its own to mute it with.");
            _muteStore[m] = Bank.Peek(cd, Bank.RecordCoeffOffset(m), 9);
            Bank.MuteOutput(cd, k);
            return $"{added}{OutName(k)} muted.";
        });
    }

    void ToggleInvert(int k)
    {
        selOut = k;
        if (NeedOwnStage(k, "Invert") is not bool add) return;
        Edit("Invert", cd =>
        {
            string added = add ? $"bq{Mixer.AddOwnStage(cd, k, ReservedRecs)} added as own stage; " : "";
            int n = Mixer.Invert(cd, k);
            return $"{added}{OutName(k)} polarity {(Mixer.IsInverted(cd, k) ? "inverted" : "normal")} (bq{n}).";
        });
    }

    void ResetMixerState()
    {
        _muteStore.Clear();
        if (dySet != null) { _dyBusy = true; dySet.SelectedIndex = Dynamics.SelectedSet(Blocks); _dyBusy = false; }
    }

    void VolumeChanged(int k, double v)
    {
        if (_suppressMix || !HaveBank) return;
        if (Baseline.Count == 0) Baseline = Blocks.Clone();
        try { Bank.SetDacAttenuation(Blocks, k, -v); }
        catch (ArgumentException) { return; }
        strips[k].VolText.Text = VolLabel(v);
    }

    static string VolLabel(double v) => v <= -Bank.DacMaxDb ? "off" : v == 0 ? "0 dB" : $"{v:0} dB";

    void VolumeDone(int k)
    {
        if (!HaveBank) return;
        Log($"{OutName(k)} volume {strips[k].VolText.Text}.");
        RefreshViews();
    }

    void DelayEdited(int k)
    {
        if (_suppressMix || !HaveBank || !Has("delay2")) return;
        var s = DelayMod.State(Blocks);
        int want;
        try { want = DelayMod.Samples(strips[k].Delay.Text.Trim().Replace(',', '.')); }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException) { Dialogs.Error(this, "Delay", e.Message); RefreshMixer(); return; }
        var g = s.Complete ? s.Groups.ToList() : [0, 0, 0, 0];
        var f = s.Complete ? s.Fine.ToList() : Enumerable.Repeat(0, 12).ToList();
        if (f[k] == want) return;
        f[k] = want;
        if (Busy || !NeedData()) return;
        try
        {
            DelayMod.CheckValues(g, f);
            Blocks = DelayMod.Configure(Blocks, g, f);
        }
        catch (ArgumentException e) { Dialogs.Error(this, "Delay", e.Message); RefreshMixer(); return; }
        Log($"{OutName(k)} delay {Fmt.F(DelayMod.Ms(want), 3)} ms ({want} samples).");
        RefreshViews();
    }

    // ------------------------------------------------------------ crossover --
    void EditCrossover(int k, bool hp) => CrossoverDialog(k, hp)?.ShowDialog();

    Window? CrossoverDialog(int k, bool hp)
    {
        if (!NeedData()) return null;
        selOut = k;
        if (Bank.IsOutputMuted(Blocks, k)) { Dialogs.Info(this, "Crossover", "Unmute the output first."); return null; }
        var sec = Crossover.Find(Blocks, k, hp, Fs);
        var start = sec.Spec is { Kind: not XoKind.Off } sp ? sp : new XoSpec(XoKind.LinkwitzRiley, 24, hp ? 80 : 2500);
        if (sec.Spec == null)
        {
            var f0 = sec.Members.Select(n => Biquad.Analyse(Bank.FilterCoeffs(Blocks, n), Fs).F0 ?? 0).Where(f => f > 0).ToList();
            if (f0.Count > 0) start = start with { Freq = Math.Round(hp ? f0.Max() : f0.Min()) };
        }
        var kinds = new[] { XoKind.Off, XoKind.Butterworth, XoKind.LinkwitzRiley, XoKind.Bessel };
        var kind = Combo(kinds.Select(Crossover.KindName), Array.IndexOf(kinds, sec.Members.Count == 0 && sec.Spec?.Kind == XoKind.Off ? XoKind.Off : start.Kind), 160);
        var slope = Combo([], -1, 110);
        var freq = Entry(Fmt.F(start.Freq, start.Freq < 100 ? 1 : 0), 90);
        var info = Text("", wrap: true);
        var canvas = new Canvas { Background = PanelBg, Height = 260, Width = 680, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left };
        var plot = new Plot(canvas) { DbMin = -42, DbMax = 6 };
        CodingData? result = null;
        string msg = "";
        void FillSlopes()
        {
            var ks = kinds[Math.Max(kind.SelectedIndex, 0)];
            var cur = slope.SelectedItem as string;
            slope.Items.Clear();
            foreach (int s in Crossover.Slopes(ks)) slope.Items.Add($"{s} dB/oct");
            slope.IsEnabled = freq.IsEnabled = ks != XoKind.Off;
            if (slope.Items.Count == 0) return;
            int want = cur != null && slope.Items.Contains(cur) ? slope.Items.IndexOf(cur) : slope.Items.IndexOf($"{start.Slope} dB/oct");
            slope.SelectedIndex = want >= 0 ? want : Math.Min(1, slope.Items.Count - 1);
        }
        void Update()
        {
            result = null;
            var ks = kinds[Math.Max(kind.SelectedIndex, 0)];
            var freqs = PlotFreqs(2);
            plot.Grid();
            plot.Curve(freqs, Biquad.ChainResponseDb(Bank.OutputChainCoeffs(Blocks, k), freqs, Fs), Muted, 1, [3, 3]);
            try
            {
                int sl = ks == XoKind.Off ? 0 : int.Parse(((string)slope.SelectedItem).Split(' ')[0]);
                var spec = new XoSpec(ks, sl, ks == XoKind.Off ? 0 : ParseD(freq.Text));
                var trial = Blocks.Clone();
                msg = Crossover.Apply(trial, k, hp, spec, ReservedRecs, Fs);
                result = trial;
                int need = Crossover.BiquadCount(spec);
                int tailFree = Crossover.FreeTailSlots(Blocks, k, Fs).Count;
                info.Text = $"{need} biquad(s) needed · this section has {sec.Members.Count} · free: {Mixer.Free(Blocks, ReservedRecs).Count}" +
                            (tailFree > 0 ? $" + {tailFree} unused bass path slot(s), used first (they act on both subwoofers)" : "") +
                            (sec.Shared ? "\nBass path filters are shared: the change applies to both subwoofer outputs." : "");
                info.Foreground = Muted;
                plot.Curve(freqs, Biquad.ChainResponseDb(Bank.OutputChainCoeffs(trial, k), freqs, Fs), OutColors[k], 2);
            }
            catch (Exception e) when (e is ArgumentException or FormatException or NullReferenceException or InvalidCastException)
            {
                info.Text = e.Message;
                info.Foreground = Err;
            }
            Draw.Label(canvas, plot.Size.W - 16, 22, "grey: now · colour: new", Muted, FontS, 1);
        }
        kind.SelectionChanged += (_, _) => { FillSlopes(); Update(); };
        slope.SelectionChanged += (_, _) => Update();
        freq.TextChanged += (_, _) => Update();
        canvas.SizeChanged += (_, _) => Update();
        FillSlopes();
        var body = new StackPanel();
        body.Children.Add(Head($"{(hp ? "High-pass" : "Low-pass")} · {OutName(k)}"));
        body.Children.Add(Note($"Now: {sec.Text}").M(0, 2, 0, 10));
        body.Children.Add(Row(Text("Type"), kind.M(8, 0, 16), Text("Slope"), slope.M(8, 0, 16), Text("Frequency"), freq.M(8, 0, 4), Text("Hz")));
        body.Children.Add(info.M(0, 10, 0, 8));
        body.Children.Add(canvas);
        body.Children.Add(Note("Butterworth: flattest passband. Linkwitz-Riley: high-pass and low-pass of the same frequency add up flat (usual choice " +
                               "for speakers). Bessel: gentlest slope, best transient response. Each 12 dB/oct needs one biquad.").M(0, 8, 0, 0));
        var w = Dialogs.Custom(this, hp ? "High-pass" : "Low-pass", body, out var bar, 740);
        bar.Children.Add(Btn("Apply", () =>
        {
            if (result == null) return;
            Blocks = result;
            Log(msg);
            w.Close();
            RefreshViews();
        }, "Accent"));
        bar.Children.Add(Btn("Cancel", () => w.Close()).M(0));
        w.Loaded += (_, _) => Update();
        return w;
    }

    // ----------------------------------------------------------------- copy --
    /// <summary>Copies the settings of one output onto another (stereo pair: left → right or back).</summary>
    Window? CopyDialog(int from)
    {
        if (!NeedData()) return null;
        var outs = Enumerable.Range(0, Bank.NOut).ToList();
        var target = Combo(outs.Select(k => $"{k}: {OutName(k)}"), Mixer.Partner(from), 230);
        var swap = Btn("⇄ Swap", () => { });
        var src = Combo(outs.Select(k => $"{k}: {OutName(k)}"), from, 230);
        bool d2 = Has("delay2");
        var cbF = new CheckBox { Content = "Filters (crossovers, EQ bands, mute, polarity)", IsChecked = true, Foreground = Fg, Margin = new Thickness(0, 4, 0, 0) };
        var cbV = new CheckBox { Content = "Volume", IsChecked = true, Foreground = Fg, Margin = new Thickness(0, 4, 0, 0) };
        var cbD = new CheckBox { Content = "Delay (usually different left/right for time alignment)", IsChecked = false, Foreground = Fg,
                                 Margin = new Thickness(0, 4, 0, 0), Visibility = d2 ? Visibility.Visible : Visibility.Collapsed };
        var info = Text("", wrap: true);
        var canvas = new Canvas { Background = PanelBg, Height = 240, Width = 680, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left };
        var plot = new Plot(canvas) { DbMin = -42, DbMax = 6 };
        CodingData? result = null;
        string msg = "";
        var stored = new Dictionary<int, byte[]>();
        var dropped = new List<int>();
        void Update()
        {
            result = null;
            int f = src.SelectedIndex, t = target.SelectedIndex;
            var freqs = PlotFreqs(2);
            plot.Grid();
            if (f < 0 || t < 0) return;
            plot.Curve(freqs, Biquad.ChainResponseDb(Bank.OutputChainCoeffs(Blocks, t), freqs, Fs), Muted, 1, [3, 3]);
            plot.Curve(freqs, Biquad.ChainResponseDb(Bank.OutputChainCoeffs(Blocks, f), freqs, Fs), OutColors[f], 1);
            try
            {
                if (f == t) throw new ArgumentException("Source and target are the same output.");
                if (cbF.IsChecked != true && cbV.IsChecked != true && cbD.IsChecked != true) throw new ArgumentException("Nothing selected.");
                var trial = Blocks.Clone();
                var parts = new List<string>();
                stored.Clear(); dropped.Clear();
                if (cbF.IsChecked == true)
                {
                    var owners = Bank.RecordOutputs(trial);
                    var srcOwn = Bank.SignalGraph(trial)[f].Chain.Where(n => owners[n].Count == 1 && owners[n][0] == f).ToList();
                    dropped.AddRange(Bank.SignalGraph(trial)[t].Chain.Where(n => owners[n].Count == 1 && owners[n][0] == t));
                    var made = Mixer.CopyFilters(trial, f, t, ReservedRecs);
                    for (int i = 0; i < made.Count; i++)
                        if (_muteStore.TryGetValue(srcOwn[i], out var raw)) stored[made[i]] = raw;    // unmute restores like the source
                    parts.Add(made.Count == 0 ? "filters (none)" : $"{made.Count} filter(s) → {string.Join(", ", made.Select(n => $"bq{n}"))}");
                }
                if (cbV.IsChecked == true) { Mixer.CopyLevel(trial, f, t); parts.Add("volume"); }
                if (cbD.IsChecked == true && d2)
                {
                    var s = DelayMod.State(trial);
                    if (!s.Complete) throw new ArgumentException("Delay is not set up yet; set a delay on any output first.");
                    var fine = s.Fine.ToList();
                    fine[t] = fine[f];
                    DelayMod.CheckValues(s.Groups, fine);
                    // Configure checks the bank CRC; the filter copy above changed the bank, so carry a valid CRC along
                    if (Bank.CheckCrc(Blocks) is { } c0 && c0.Calc == c0.Stored) Bank.FixCrc(trial);
                    trial = DelayMod.Configure(trial, s.Groups, fine);
                    parts.Add($"delay {Fmt.F(DelayMod.Ms(fine[t]), 3)} ms");
                }
                msg = $"Copied {OutName(f)} → {OutName(t)}: {string.Join(", ", parts)}.";
                result = trial;
                info.Text = msg + (Bank.SignalGraph(Blocks)[t].Source.IsSum ? "\nBass path slots are shared by both subwoofers and stay as they are." : "");
                info.Foreground = Muted;
                plot.Curve(freqs, Biquad.ChainResponseDb(Bank.OutputChainCoeffs(trial, t), freqs, Fs), OutColors[t], 2);
            }
            catch (ArgumentException e)
            {
                info.Text = e.Message;
                info.Foreground = Err;
            }
            Draw.Label(canvas, plot.Size.W - 16, 22, "thin: source · grey: target now · thick: target new", Muted, FontS, 1);
        }
        swap.Click += (_, _) => { int a = src.SelectedIndex; src.SelectedIndex = target.SelectedIndex; target.SelectedIndex = a; };
        src.SelectionChanged += (_, _) => Update();
        target.SelectionChanged += (_, _) => Update();
        foreach (var cb in new[] { cbF, cbV, cbD }) { cb.Checked += (_, _) => Update(); cb.Unchecked += (_, _) => Update(); }
        canvas.SizeChanged += (_, _) => Update();
        var body = new StackPanel();
        body.Children.Add(Head("Copy output settings"));
        body.Children.Add(Note("Makes the target equal to the source, e.g. to set left and right of a stereo pair alike. " +
                               "The target's own filters are replaced; its input stays.").M(0, 2, 0, 10));
        body.Children.Add(Row(Text("From"), src.M(8, 0, 12), swap.M(0, 0, 12), Text("To"), target.M(8, 0, 0)));
        body.Children.Add(cbF.M(0, 10, 0, 0));
        body.Children.Add(cbV);
        body.Children.Add(cbD);
        body.Children.Add(info.M(0, 10, 0, 8));
        body.Children.Add(canvas);
        var w = Dialogs.Custom(this, "Copy to", body, out var bar, 740);
        bar.Children.Add(Btn("Copy", () =>
        {
            if (result == null) return;
            Blocks = result;
            foreach (int n in dropped) _muteStore.Remove(n);
            foreach (var (n, raw) in stored) _muteStore[n] = raw;
            selOut = target.SelectedIndex;
            Log(msg);
            w.Close();
            RefreshViews();
        }, "Accent"));
        bar.Children.Add(Btn("Cancel", () => w.Close()).M(0));
        w.Loaded += (_, _) => Update();
        return w;
    }

    // ----------------------------------------------------------------- plot --
    void DrawMixPlot()
    {
        if (mixP == null) return;
        var freqs = PlotFreqs(2);
        double[]? sum = HaveBank && sumOuts.Count > 0
            ? Summation.SumDb(Blocks, sumOuts, freqs, sumDelay && Has("delay2"), sumDelay && Has("rear_delay") && !Has("delay2"), Fs) : null;
        mixP.DbMax = sum == null ? 6 : Math.Clamp(Math.Ceiling(sum.Max() / 6) * 6, 6, 24);
        mixP.Grid();
        if (!HaveBank) return;
        foreach (var o in Bank.SignalGraph(Blocks))
        {
            if (o.Source.IsNull || o.Source.Kind == SourceKind.Loop || o.Output == selOut) continue;
            var c = new SolidColorBrush(((SolidColorBrush)OutColors[o.Output]).Color) { Opacity = 0.35 };
            mixP.Curve(freqs, Biquad.ChainResponseDb(Bank.OutputChainCoeffs(Blocks, o.Output), freqs, Fs), c, 1);
        }
        var sel = Bank.SignalGraph(Blocks)[selOut];
        if (!sel.Source.IsNull && sel.Source.Kind != SourceKind.Loop)
            mixP.Curve(freqs, Biquad.ChainResponseDb(Bank.OutputChainCoeffs(Blocks, selOut), freqs, Fs), OutColors[selOut], 2.5);
        string sumText = "";
        if (sum != null)
        {
            mixP.Curve(freqs, sum, Fg, 2, [6, 3]);
            double top = sum.Max();
            sumText = $"Dashed: sum of outputs {string.Join(" + ", sumOuts)} incl. volume{(sumDelay ? " and delay" : ", delay ignored")}, max {Fmt.F(top, 1, true)} dB";
        }
        Draw.Label(mixPlot, mixP.Ml + 8, 22, $"Frequency response · {OutName(selOut)} (others faint)", Muted, FontS);
        if (sumText != "") Draw.Label(mixPlot, mixP.Ml + 8, 38, sumText, Fg, FontS);
    }

    // ------------------------------------------------------------- sum bar --
    /// <summary>Output chips above the plot: the ticked outputs are added up (complex) into one dashed curve.</summary>
    void BuildSumBar()
    {
        sumBar.Children.Clear();
        var lab = Text("Sum:", Muted, FontS).Tip("Total response of the ticked outputs: filters, polarity, volume and delay added as complex " +
                                                 "numbers (phase counts). Assumes the same signal on all inputs and speakers at equal " +
                                                 "distance; room and speakers are not included.");
        lab.VerticalAlignment = VerticalAlignment.Center;
        lab.Margin = new Thickness(0, 0, 6, 0);
        sumBar.Children.Add(lab);
        for (int k = 0; k < Bank.NOut; k++)
        {
            int kk = k;
            var b = SmallToggle($"{k}", () =>
            {
                if (!sumOuts.Remove(kk)) sumOuts.Add(kk);
                RefreshSumBar();
                DrawMixPlot();
            });
            b.Width = 26;
            b.Margin = new Thickness(0, 0, 2, 0);
            b.Tag = k;
            sumBar.Children.Add(b);
        }
        void Preset(string text, string tip, Func<IEnumerable<int>> pick)
        {
            var b = SmallToggle(text, () => { sumOuts.Clear(); sumOuts.UnionWith(pick()); RefreshSumBar(); DrawMixPlot(); });
            b.Padding = new Thickness(5, 2, 5, 2);
            b.Margin = new Thickness(4, 0, 0, 0);
            b.ToolTip = tip;
            sumBar.Children.Add(b);
        }
        Preset("Left", "Even outputs that play something (left side incl. subwoofer)", () => Playing().Where(k => k % 2 == 0));
        Preset("Right", "Odd outputs that play something (right side incl. subwoofer)", () => Playing().Where(k => k % 2 == 1));
        Preset("All", "All outputs that play something", Playing);
        Preset("None", "No sum curve", () => []);
        sumDelayBtn = SmallToggle("Delay", () => { sumDelay = !sumDelay; RefreshSumBar(); DrawMixPlot(); });
        sumDelayBtn.Padding = new Thickness(6, 2, 6, 2);
        sumDelayBtn.Margin = new Thickness(10, 0, 0, 0);
        sumDelayBtn.ToolTip = "On: the delays are part of the sum (electrical sum, as a microphone at equal distance would see it). " +
                              "Off: delays ignored, an estimate of the sum at the listening position when the delays exactly " +
                              "compensate the different speaker distances.";
        sumBar.Children.Add(sumDelayBtn);
    }

    IEnumerable<int> Playing() => HaveBank
        ? Bank.SignalGraph(Blocks).Where(o => !o.Source.IsNull && o.Source.Kind != SourceKind.Loop).Select(o => o.Output).ToList()
        : [];

    void RefreshSumBar()
    {
        var playing = Playing().ToHashSet();
        sumOuts.IntersectWith(playing.Count > 0 ? playing : sumOuts);    // outputs that went silent drop out
        foreach (var b in sumBar.Children.OfType<Button>())
        {
            if (b.Tag is not int k) continue;
            bool on = sumOuts.Contains(k);
            Toggle(b, on, OutColors[k]);
            b.Visibility = playing.Count == 0 || playing.Contains(k) ? Visibility.Visible : Visibility.Collapsed;
            b.ToolTip = $"{OutName(k)}: {(on ? "in" : "not in")} the sum curve";
        }
        if (sumDelayBtn != null) Toggle(sumDelayBtn, sumDelay, Accent);
    }
}
