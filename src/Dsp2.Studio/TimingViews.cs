using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Dsp2.Core;
using static Dsp2.Studio.Ui;

namespace Dsp2.Studio;

public sealed partial class MainWindow
{
    static readonly int[] DelayFreqs = [40, 60, 80, 120, 200, 1000, 5000];
    FrameworkElement hdRow = null!;
    TextBlock lblHd = null!;
    TextBox hdMs = null!;
    RadioButton gdModeGd = null!, gdModePh = null!;
    ComboBox gdRef = null!;
    bool _suppressGd;
    Table tvGd = null!;
    Canvas gc = null!;
    Plot gplot = null!;

    TextBlock dlStatus = null!, dlBudget = null!;
    readonly List<TextBox> dlGroup = new(), dlFine = new();
    readonly List<TextBlock> dlFineLbl = new();

    readonly Dictionary<string, TextBox> ld = new();
    Canvas lc = null!;

    Table tvCod = null!;
    TextBlock lblCod = null!;

    bool PhaseMode => gdModePh.IsChecked == true;

    // --------------------------------------------------------------- timing --
    void BuildTiming()
    {
        lblHd = Text("");
        hdMs = Entry("0", 70).Tip("0 = off, 0.045..3.016 ms (n+1 samples, n = 1..132). BMW firmware: Y:$DD of DSP 2, delays words rx2/rx3.");
        hdRow = Row(Head("Rear delay (block 45:05)"), lblHd.M(12), Text("new").M(12, 0, 4), hdMs, Text("ms").M(4, 0, 6),
                    Btn("Set", SetHd, tip: "Write 45:05 into the loaded data (local edit; applied after Write and reset)."));
        gdModeGd = new RadioButton { Content = "Group delay (ms)", IsChecked = true, GroupName = "gd", Margin = new Thickness(10, 0, 0, 0) };
        gdModePh = new RadioButton { Content = "Phase (deg)", GroupName = "gd", Margin = new Thickness(10, 0, 0, 0) };
        gdModeGd.Checked += (_, _) => RefreshTiming();
        gdModePh.Checked += (_, _) => RefreshTiming();
        gdRef = Combo(["absolute"], 0, 260).Tip("Phase only: difference to the chosen output (0° = in phase, ±180° = opposite).");
        gdRef.SelectionChanged += (_, _) => { if (!_suppressGd) RefreshTiming(); };
        var mode = Row(Head("View"), gdModeGd, gdModePh, Text("Reference").M(20, 0, 4), gdRef,
                       Note("Select rows (Ctrl+click) to plot only those outputs").M(16));
        var cols = new List<(string, string, double)> { ("k", "Output", 180), ("hd", "Rear delay", 80), ("pol", "Polarity", 80), ("src", "Source", 62) };
        cols.AddRange(DelayFreqs.Select(fr => (fr.ToString(), fr < 1000 ? $"{fr} Hz" : $"{fr / 1000} kHz", 58.0)));
        tvGd = new Table(cols.ToArray(), multi: true, center: 1, 2);
        tvGd.View.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (tvGd.HitCell(e) is { } h && h.Col is "hd" or "pol")
            {
                if (h.Col == "hd") ToggleHeckdelay(int.Parse(h.Key));
                else TogglePolarity(int.Parse(h.Key));
                e.Handled = true;           // tick click keeps the plot selection
            }
        };
        tvGd.View.SelectionChanged += (_, _) => DrawTiming();
        gc = new Canvas { Background = PanelBg, ClipToBounds = true };
        gplot = new Plot(gc) { DbMin = -4, DbMax = 28, Step = 4, Ml = 56, Label = v => $"{Fmt.F(v, 0)} ms" };
        gc.SizeChanged += (_, _) => DrawTiming();
        var body = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        tvGd.View.Width = 180 + 80 + 80 + 62 + 58 * DelayFreqs.Length + 24;
        DockPanel.SetDock(tvGd.View, Dock.Left);
        body.Children.Add(tvGd.View);
        body.Children.Add(gc.M(10));
        var note = Note("Group delay or phase from the coding: filter chain incl. sum path, frame lag and rear delay; without speakers and without " +
                        "processing common to all outputs. Phase wrapped to ±180°; 'relative to' shows the phase difference, e.g. woofer vs. midrange at the crossover.\n" +
                        "Rear delay = n+1 samples (0 = off, max. 133 = 3.016 ms), one value for all ticked outputs. The BMW firmware has no per-channel delay " +
                        "(DSP report 21-23); the delay mod adds one (Delay tab).\n" +
                        "Click 'Polarity' to invert an output relative to the loaded state: the numerator (b0..b2) of a biquad that lies only on this output is " +
                        "negated, magnitude unchanged, phase +180° at all frequencies. Live transfer mutes the converters around it.\n" +
                        "Click 'Rear delay' to move the output to the delayed word (left rx2, right rx3) or back to rx0/rx1. This changes the routing (filter bank, " +
                        "CRC on write). For the subwoofer it toggles block 42 byte 2 bit 1 (both sub outputs).\n" +
                        "Front and rear words are equal only without surround. Block 45 is outside the filter bank CRC; applied after reset 1C 00.");
        var dp = new DockPanel();
        DockPanel.SetDock(hdRow, Dock.Top);
        DockPanel.SetDock(mode, Dock.Top);
        DockPanel.SetDock(note, Dock.Bottom);
        dp.Children.Add(hdRow);
        dp.Children.Add(mode.M(0, 8));
        dp.Children.Add(note.M(0, 8));
        dp.Children.Add(body);
        AddTab("Timing", Pad(dp));
    }

    void RefreshTiming()
    {
        if (tvGd == null) return;
        var hd = Blocks.Count > 0 ? Timing.RearDelay(Blocks, Fs) : null;
        if (hd != null)
        {
            var src = hd.SumFront switch { true => "sum path: word 0/1", false => "sum path: word 2/3 (delayed)", null => "sum path: ?" };
            lblHd.Text = $"${hd.Value:X2} = {hd.Samples} samples = {Fmt.F(hd.Ms, 3)} ms = {Fmt.F(hd.M * 100, 0)} cm, outputs " +
                         (hd.Outputs.Count > 0 ? string.Join(", ", hd.Outputs) : "-") + $";  {src}";
            hdMs.Text = Fmt.F(hd.Ms, 3);
        }
        else lblHd.Text = "Block 45 missing";
        if (!HaveBank) { tvGd.Fill([]); DrawTiming(); return; }
        int? rf = GdRefOutput();
        var rows = new List<Row>();
        foreach (var o in Bank.SignalGraph(Blocks))
        {
            if (o.Source.IsNull) continue;
            int k = o.Output;
            var gd = GdValues(k, DelayFreqs.Select(f => (double)f).ToArray(), rf);
            var on = Timing.OutputHeckdelay(Blocks, k);
            bool inv = HaveBaseBank && Bank.OutputInverted(Blocks, Baseline, k);
            bool changed = HaveBaseBank && (Timing.OutputHeckdelay(Baseline, k) != on || inv);
            rows.Add(Table.R(k.ToString(), new[] { OutName(k), on switch { true => "✓", false => "—", null => "?" }, inv ? "− inverted" : "+",
                                                  o.Source.Kind == SourceKind.Loop ? "Schleife" : o.Source.RootName }
                                           .Concat(gd.Select(GdFmt)), changed));
        }
        tvGd.Fill(rows);
        DrawTiming();
    }

    int? GdRefOutput()
    {
        int i = gdRef.SelectedIndex;
        if (!PhaseMode || i <= 0 || !HaveBank) return null;
        var s = Bank.SignalGraph(Blocks)[i - 1].Source;
        return s.IsNull || s.Kind == SourceKind.Loop ? null : i - 1;
    }

    double[] GdValues(int k, double[] freqs, int? rf)
        => PhaseMode ? Bank.OutputPhaseDeg(Blocks, k, freqs, Fs, reference: rf) : Bank.OutputGroupDelayMs(Blocks, k, freqs, Fs);

    string GdFmt(double v)
    {
        if (double.IsNaN(v)) return "–";
        return PhaseMode ? $"{(int)Math.Round(v, MidpointRounding.ToEven):+0;-0;+0}°" : Fmt.F(v, 2);
    }

    void TogglePolarity(int k)
    {
        if (!NeedData()) return;
        if (!HaveBaseBank) { Dialogs.Error(this, "Polarity", "No baseline bank loaded."); return; }
        bool want = !Bank.OutputInverted(Blocks, Baseline, k);
        int? n;
        try { n = Bank.InvertOutput(Blocks, k, Baseline, want); }
        catch (ArgumentException e) { Dialogs.Error(this, "Polarity", e.Message); return; }
        Log($"Output {k} polarity {(want ? "inverted" : "normal")} (record {n?.ToString() ?? "None"} numerator negated; applied with Write or Send live).");
        RefreshViews();
    }

    void ToggleHeckdelay(int k)
    {
        if (!NeedData()) return;
        bool on = Timing.OutputHeckdelay(Blocks, k) != true;
        List<int> outs;
        try { outs = Timing.SetOutputHeckdelay(Blocks, k, on); }
        catch (ArgumentException e) { Dialogs.Error(this, "Rear delay", e.Message); return; }
        Log($"Output {string.Join(", ", outs)} " + (on ? "moved to the rear delay." : "without rear delay."));
        RefreshViews();
    }

    void DrawTiming()
    {
        if (gplot == null) return;
        var p = gplot;
        bool phase = PhaseMode;
        if (phase) { p.DbMin = -180; p.DbMax = 180; p.Step = 45; p.Label = v => Fmt.F(v, 0, true) + "°"; }
        else { p.DbMin = -4; p.DbMax = 28; p.Step = 4; p.Label = v => $"{Fmt.F(v, 0)} ms"; }
        p.Grid();
        if (!HaveBank) return;
        var freqs = PlotFreqs(2);
        int? rf = GdRefOutput();
        var only = tvGd.SelectedKeys.Select(int.Parse).ToHashSet();
        foreach (var o in Bank.SignalGraph(Blocks))
        {
            int k = o.Output;
            if (o.Source.IsNull || (only.Count > 0 && !only.Contains(k)) || k == rf) continue;
            var vals = GdValues(k, freqs, rf);
            if (!phase) { p.Curve(freqs, vals, OutColors[k]); continue; }
            // wrapped phase: new segment at each ±180° jump
            var sf = new List<double>();
            var sv = new List<double>();
            for (int i = 0; i < freqs.Length; i++)
            {
                double v = vals[i];
                if (double.IsNaN(v) || (sv.Count > 0 && Math.Abs(v - sv[^1]) > 180))
                {
                    p.Curve(sf, sv, OutColors[k]);
                    sf.Clear(); sv.Clear();
                }
                if (!double.IsNaN(v)) { sf.Add(freqs[i]); sv.Add(v); }
            }
            p.Curve(sf, sv, OutColors[k]);
        }
        var what = phase ? "Phase" : "Group delay";
        if (rf is int r) what += $" relative to {OutName(r)}";
        Draw.Label(gc, p.Ml + 8, 24, $"{what} per output (colours as in Response)", Muted, FontS);
    }

    void SetHd()
    {
        if (Blocks.Get(Timing.ConstBlock) == null) { Dialogs.Info(this, "Note", "Block 45 is not loaded."); return; }
        try
        {
            int v = Timing.SetHeckdelay(Blocks, ParseD(hdMs.Text), Fs);
            Log($"Rear delay 45:05 = ${v:X2} ({Timing.HeckdelaySamples(v)} samples) set.");
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            Dialogs.Error(this, "Rear delay", e.Message);
            return;
        }
        RefreshViews();
    }

    // ---------------------------------------------------------------- delay --
    void BuildDelay2()
    {
        dlStatus = Note("");
        var grp = new Grid { Margin = new Thickness(0, 0, 24, 0) };
        grp.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grp.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void At(Grid g, UIElement e, int r, int c, int cs = 1)
        {
            while (g.RowDefinitions.Count <= r) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(e, r); Grid.SetColumn(e, c); Grid.SetColumnSpan(e, cs);
            g.Children.Add(e);
        }
        At(grp, Head("Groups · DSP 1 (ms)").M(0, 0, 0, 4), 0, 0, 2);
        for (int i = 0; i < DelayMod.Groups.Length; i++)
        {
            var name = DelayMod.Groups[i];
            At(grp, Text(name), i + 1, 0);
            var e = Entry("0", 90).Tip($"Group {name}: delay before the speaker filters, 0..{DelayMod.GroupMax} samples " +
                                      $"(0..{Fmt.F(DelayMod.Ms(DelayMod.GroupMax), 3)} ms). Y:$AC+{i} of DSP 1.");
            e.Margin = new Thickness(8, 2, 8, 2);
            e.TextChanged += (_, _) => DelayPreview();
            dlGroup.Add(e);
            busyControls.Add(e);
            At(grp, e, i + 1, 1);
        }
        var fine = new Grid();
        for (int c = 0; c < 8; c++) fine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        At(fine, Head("Fine · DSP 2, per output (ms)").M(0, 0, 0, 4), 0, 0, 8);
        for (int k = 0; k < 12; k++)
        {
            int r = k / 4, c = k % 4;
            var lab = Text($"Output {k}");
            lab.Margin = new Thickness(c == 0 ? 0 : 12, 0, 4, 0);
            dlFineLbl.Add(lab);
            At(fine, lab, r + 1, 2 * c);
            var e = Entry("0", 80).Tip($"Output {k}: delay after the speaker filters. All 12 outputs share {DelayMod.FineBudget} samples " +
                                      $"({Fmt.F(DelayMod.Ms(DelayMod.FineBudget), 3)} ms). Record bq{36 + k / 3} word {k % 3}.");
            e.Margin = new Thickness(0, 2, 0, 2);
            e.TextChanged += (_, _) => DelayPreview();
            dlFine.Add(e);
            busyControls.Add(e);
            At(fine, e, r + 1, 2 * c + 1);
        }
        dlBudget = Text("");
        var bar = Row();
        foreach (var (text, cmd, hint) in new (string, Action, string)[]
                 {
                     ("Apply", () => DelayApply(), "Round to samples and write the values into the loaded data (local only)."),
                     ("All zero", DelayZero, "Set all 16 delays to 0 and apply."),
                     ("Send live …", DoLiveBank, "Send the edited state to the DSP RAM: 1C 14 (groups) and 1C 22 (fine), DAC muted during the change. EEPROM unchanged."),
                     ("Write …", DoWrite, "Store in EEPROM with read-back. Applied live, no restart."),
                 })
        {
            var b = Btn(text, cmd, text == "Apply" ? "Accent" : null, hint);
            busyControls.Add(b);
            bar.Children.Add(b);
        }
        var sp = new StackPanel();
        sp.Children.Add(Head("Two-stage delay  ·  mod firmware"));
        sp.Children.Add(dlStatus.M(0, 2, 0, 8));
        sp.Children.Add(Row(grp, fine));
        sp.Children.Add(dlBudget.M(0, 8, 0, 4));
        sp.Children.Add(bar.M(0, 4, 0, 8));
        sp.Children.Add(Note("Grid 1 sample = 22.676 µs at 44.1 kHz. Groups follow the input routing (E86: VL → out 0/2/4, VR → 1/3/5, HL → 8, HR → 9). " +
                             "Fine values add per output. Records bq36–39 hold the fine values and are not filters. Surround and the BMW rear delay are " +
                             "replaced by this function. Live changes mute the DAC for one telegram cycle; values are kept in EEPROM only after Write.").M(0, 4));
        var t = AddTab("Delay", Pad(new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }));
        // after Timing
        nb.Items.Remove(t);
        nb.Items.Insert(nb.Items.IndexOf(tabs["Overview"]) + 1, t);
    }

    (List<int> G, List<int> F) DelayValues()
        => (dlGroup.Select(e => DelayMod.Samples(e.Text.Trim().Replace(',', '.'))).ToList(),
            dlFine.Select(e => DelayMod.Samples(e.Text.Trim().Replace(',', '.'))).ToList());

    void DelayPreview()
    {
        if (dlBudget == null || dlFine.Count < 12) return;
        try
        {
            var (g, f) = DelayValues();
            DelayMod.CheckValues(g, f);
            dlBudget.Text = $"Fine budget {f.Sum()} / {DelayMod.FineBudget} samples, {DelayMod.FineBudget - f.Sum()} free   ·   groups {string.Join(", ", g)} samples";
            dlBudget.Foreground = Fg;
        }
        catch (Exception e) when (e is ArgumentException or FormatException or ArithmeticException)
        {
            dlBudget.Text = e.Message;
            dlBudget.Foreground = Err;
        }
    }

    void RefreshDelay2()
    {
        if (dlStatus == null) return;
        var p = EffectiveProfile;
        var s = HaveBank ? DelayMod.State(Blocks) : null;
        if (s is { Complete: true })
            for (int i = 0; i < 16; i++)
            {
                int n = i < 4 ? s.Groups[i] : s.Fine[i - 4];
                var txt = DelayMod.Ms(n).ToString("F6", System.Globalization.CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');
                (i < 4 ? dlGroup[i] : dlFine[i - 4]).Text = txt;
            }
        dlStatus.Text = p == null || !p.Has("delay2") ? "Connected firmware has no two-stage delay."
            : p.Source.StartsWith("EEPROM") ? "Delay parameters found in the loaded data. Identify the device before writing."
            : s is { Complete: true } ? $"{p.Name}: parameters loaded."
            : $"{p.Name}: no delay parameters stored yet; Apply creates them.";
    }

    bool DelayApply()
    {
        if (Busy || !NeedData()) return false;
        try
        {
            var (g, f) = DelayValues();
            Blocks = DelayMod.Configure(Blocks, g, f);
            Log($"Delay applied locally: groups [{string.Join(", ", g)}], fine [{string.Join(", ", f)}] samples.");
        }
        catch (Exception e) when (e is ArgumentException or FormatException or ArithmeticException)
        {
            Dialogs.Error(this, "Delay", e.Message);
            return false;
        }
        RefreshViews();
        return true;
    }

    void DelayZero()
    {
        foreach (var e in dlGroup.Concat(dlFine)) e.Text = "0";
        DelayApply();
    }

    // ------------------------------------------------------------- loudness --
    void BuildLoudness()
    {
        var form = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        for (int c = 0; c < 3; c++) form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var items = new (string Key, string Label, string Hint)[]
        {
            ("threshold", "Threshold", "Volume step where the boost starts (45:08)"),
            ("num", "Slope numerator", "Boost per step = numerator / denominator (45:09)"),
            ("den", "Slope denominator", "1..255 (45:0A)"),
            ("corner", "Corner (Hz)", "50..400 Hz, clamped by the firmware (45:0B-0C)"),
        };
        for (int i = 0; i < items.Length; i++)
        {
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = Text(items[i].Label);
            var e = Entry("", 80);
            e.Margin = new Thickness(8, 2, 8, 2);
            var h = Note(items[i].Hint);
            foreach (var (el, c) in new (UIElement, int)[] { (l, 0), (e, 1), (h, 2) })
            {
                Grid.SetRow(el, i); Grid.SetColumn(el, c);
                form.Children.Add(el);
            }
            ld[items[i].Key] = e;
        }
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var apply = Btn("Apply", SetLoudness, "Accent", "Write the four values into block 45 of the loaded data (local edit).");
        apply.Margin = new Thickness(8, 8, 0, 0);
        apply.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetRow(apply, 4); Grid.SetColumn(apply, 1);
        form.Children.Add(apply);
        lc = new Canvas { Background = PanelBg, MinHeight = 260, ClipToBounds = true };
        lc.SizeChanged += (_, _) => DrawLoudness();
        var note = Note("Loudness boosts bass (and treble) at low volume.\nOn/off: radio bus message $36 (class $20) or diagnostic 1C 15; not linked to the roof " +
                        "or other vehicle signals.\nAmount: boost = (step - threshold) × numerator/denominator, never negative, max. 20 (firmware value 39:85F7). " +
                        "Applied in DSP 1 as a first-order filter at the corner frequency (38:B1B1).\nHypothesis: the volume step counts attenuation steps " +
                        "(higher = quieter); not measured. Evidence: DSP report section 19.");
        var dp = new DockPanel();
        DockPanel.SetDock(form, Dock.Top);
        DockPanel.SetDock(note, Dock.Bottom);
        dp.Children.Add(form);
        dp.Children.Add(note.M(0, 8));
        dp.Children.Add(lc);
        AddTab("Loudness", Pad(dp));
    }

    void RefreshLoudness()
    {
        var p = Blocks.Count > 0 ? Coding.Loudness(Blocks) : null;
        ld["threshold"].Text = p?.Threshold.ToString() ?? "";
        ld["num"].Text = p?.Num.ToString() ?? "";
        ld["den"].Text = p?.Den.ToString() ?? "";
        ld["corner"].Text = p?.Corner.ToString() ?? "";
        DrawLoudness();
    }

    void SetLoudness()
    {
        if (Blocks.Get(Timing.ConstBlock) == null) { Dialogs.Info(this, "Note", "Block 45 is not loaded."); return; }
        try
        {
            int t = ParseInt0(ld["threshold"].Text), n = ParseInt0(ld["num"].Text), d = ParseInt0(ld["den"].Text), c = ParseInt0(ld["corner"].Text);
            Coding.SetLoudness(Blocks, t, n, d, c);
            Log($"Loudness: threshold {t}, slope {n}/{d}, corner {c} Hz.");
        }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
        {
            Dialogs.Error(this, "Loudness", e.Message);
            return;
        }
        RefreshViews();
    }

    void DrawLoudness()
    {
        var c = lc;
        if (c == null) return;
        c.Children.Clear();
        var p = Blocks.Count > 0 ? Coding.Loudness(Blocks) : null;
        double w = Math.Max(c.ActualWidth, 300), h = Math.Max(c.ActualHeight, 160);
        double ml = 50, mr = 20, mt = 20, mb = 30;
        const int steps = 80;
        double X(double s) => ml + (w - ml - mr) * s / steps;
        double Y(double v) => mt + (h - mt - mb) * (1 - v / 20);
        Draw.Rect(c, ml, mt, w - mr - ml, h - mb - mt, null, LineBr);
        for (int v = 0; v <= 20; v += 5)
        {
            Draw.Line(c, ml, Y(v), w - mr, Y(v), Ui.GridBr);
            Draw.Label(c, ml - 6, Y(v), v.ToString(), Muted, FontS, 1);
        }
        for (int s = 0; s <= steps; s += 10) Draw.Label(c, X(s), h - mb + 12, s.ToString(), Muted, FontS, 0.5);
        Draw.Label(c, ml + 8, mt + 10, "Boost (firmware value, max. 20) vs. volume step", Muted, FontS);
        if (p == null) return;
        var pts = new PointCollection();
        for (int s = 0; s <= steps; s++) pts.Add(new Point(X(s), Y(Coding.LoudnessBoost(p, s))));
        c.Children.Add(new Polyline { Points = pts, Stroke = Accent, StrokeThickness = 2 });
        c.Children.Add(new Line { X1 = X(p.Threshold), Y1 = mt, X2 = X(p.Threshold), Y2 = h - mb, Stroke = Warn, StrokeDashArray = [3, 3] });
    }

    // --------------------------------------------------------------- coding --
    void BuildCoding()
    {
        var top = Row(Text("Set the complete coding to the BMW default:"));
        foreach (var v in Coding.Variants)
            top.Children.Add(Btn(v.ToUpperInvariant(), () => ResetCoding(v),
                                 tip: $"All C02 parameters (blocks 45/46 and filter bank 47..7D) = variant {v.ToUpperInvariant()}; CRC fixed. Local edit.").M(6));
        tvCod = new Table([("name", "Parameter (C02)", 230), ("loc", "Block:Byte", 85), ("raw", "Raw", 80), ("var", "Variant", 130), ("val", "Value", 170), ("mean", "Meaning", 470)]);
        tvCod.View.MouseDoubleClick += (_, _) => EditCoding();
        tvCod.View.SelectionChanged += (_, _) => ShowCodingDetail();
        lblCod = Text("Select a parameter for details.", wrap: true);
        var note = Note("Double-click a parameter: choose a variant from the BMW C02 file or enter the raw value (hex). Yellow = changed against the " +
                        "loaded state; applied after Write and reset (blocks 45/46 have no live path).\nE83/E85/E86 sets every C02 parameter to the BMW " +
                        "default: presets, constants (blocks 45/46) and the complete filter bank, then fixes the CRC.\nLoudness has its own tab. " +
                        "'Variant' shows the matching default (e83/e85/e86) if the value equals one.");
        var dp = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(note, Dock.Bottom);
        DockPanel.SetDock(lblCod, Dock.Bottom);
        dp.Children.Add(top.M(0, 0, 0, 6));
        dp.Children.Add(note.M(0, 8));
        dp.Children.Add(lblCod.M(0, 8));
        dp.Children.Add(tvCod.View);
        AddTab("Coding", Pad(dp));
    }

    void RefreshCoding()
    {
        if (Blocks.Count == 0) { tvCod.Fill([]); ShowCodingDetail(); return; }
        var bse = Baseline.Count > 0 ? Coding.Values(Baseline).ToDictionary(c => c.Name, c => c.Raw) : new();
        tvCod.Fill(Coding.Values(Blocks).Where(c => !Coding.LoudnessParamNames.Contains(c.Name)).Select(c =>
            Table.R(c.Name, [c.Name, $"{c.Block:X2}:{c.Start:X2}" + (c.Mask != 0xFF ? $" &{c.Mask:X2}" : ""), c.Raw,
                             c.Label.Length > 0 ? c.Label : "—", c.Human, c.Meaning],
                    bse.TryGetValue(c.Name, out var raw) && raw != c.Raw)));
        ShowCodingDetail();
    }

    CodingValue? SelectedCoding()
        => tvCod.Selected is { } name && Blocks.Count > 0 ? Coding.Values(Blocks).FirstOrDefault(x => x.Name == name) : null;

    void ShowCodingDetail()
    {
        var c = SelectedCoding();
        if (c == null) { lblCod.Text = "Select a parameter for details."; return; }
        var opts = string.Join(", ", c.Options.Select(o => $"{o.Variant} = {o.Hex}"));
        lblCod.Text = $"{c.Name}: {c.Meaning}\n" + (c.Detail.Length > 0 ? c.Detail + "\n" : "") + $"C02 defaults: {opts}";
    }

    void EditCoding()
    {
        var c = SelectedCoding();
        if (c == null) return;
        bool bit = c.Mask != 0xFF;
        var body = new StackPanel();
        body.Children.Add(Head(c.Name));
        body.Children.Add(Note(c.Meaning + (c.Detail.Length > 0 ? "\n\n" + c.Detail : "")).M(0, 2, 0, 10));
        body.Children.Add(Text("Variant (C02)"));
        var box = Combo(c.Options.Select(o => $"{o.Variant}  ({o.Hex})"), -1, 360);
        body.Children.Add(box.M(0, 0, 0, 8));
        body.Children.Add(Text(bit ? "Bit set (1) / clear (0)" : $"or raw value, hex ({c.Length} byte)"));
        var raw = Entry(bit ? c.Value.ToString() : c.Raw, 200);
        raw.HorizontalAlignment = HorizontalAlignment.Left;
        body.Children.Add(raw);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0) return;
            var hex = c.Options[box.SelectedIndex].Hex;
            raw.Text = bit ? (Convert.ToInt32(hex.Replace(" ", ""), 16) != 0 ? "1" : "0") : hex;
        };
        var w = Dialogs.Custom(this, c.Name, body, out var bar);
        bar.Children.Add(Btn("Apply", () =>
        {
            var txt = raw.Text.Trim();
            try
            {
                byte[] val = bit ? [(byte)(ParseInt0(txt) != 0 ? 1 : 0)] : Convert.FromHexString(txt.Replace(" ", ""));
                Coding.SetValue(Blocks, c.Name, val);
            }
            catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
            {
                Dialogs.Error(w, c.Name, e.Message);
                return;
            }
            Log($"Coding {c.Name} = {txt}");
            w.Close();
            RefreshViews();
        }, "Accent"));
        bar.Children.Add(Btn("Cancel", () => w.Close()).M(0));
        w.ShowDialog();
    }

    void ResetCoding(string variant)
    {
        if (!NeedData()) return;
        if (!Dialogs.Ask(this, "Reset coding", $"Set every BMW C02 parameter to the {variant.ToUpperInvariant()} default?\n\n" +
                         "Affects presets, vehicle constants and the complete filter bank. Own filter, rear delay and loudness edits are lost. Local until Write."))
            return;
        var changed = Coding.Reset(Blocks, variant);
        Log($"Coding set to {variant.ToUpperInvariant()}: {changed.Count} parameter(s) changed.");
        RefreshViews();
    }
}
