using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Dsp2.Core;
using static Dsp2.Studio.Ui;

namespace Dsp2.Studio;

/// <summary>A filter row of the Studio: decoded record; on the delay mod records 36..39 are delay data.</summary>
public sealed class FRow(FilterRecord r, bool delayParam)
{
    public FilterRecord R { get; } = r;
    public bool DelayParam { get; } = delayParam;
    public int N => R.N;
    /// <summary>null = delay parameters.</summary>
    public FilterType? Type => DelayParam ? null : R.Type;
    public double? F0 => DelayParam ? null : R.Analysis.F0;
    public double? Q => DelayParam ? null : R.Analysis.Q;
    public double Gain => DelayParam ? 0 : R.Analysis.Gain;
    public string TypeText => DelayParam ? "Delay data" : R.Type.Display() + (R.Analysis.Inverted ? " (polarity inverted)" : "");

    /// <summary>Short text for a filter chip.</summary>
    public string Short
    {
        get
        {
            if (DelayParam) return "delay";
            var t = R.Type;
            if (t == FilterType.Empty) return "empty";
            if (t is FilterType.Identity or FilterType.Constant) return Biquad.FlipsPolarity(R.Analysis, R.Coeff) ? "thru Ø" : "thru";
            var abbr = t switch
            {
                FilterType.HighPass => "HP", FilterType.HpLike => "HP~", FilterType.LowPass => "LP",
                FilterType.PeakEq => "EQ", FilterType.BandPass => "BP", _ => "?",
            };
            string inv = R.Analysis.Inverted ? " Ø" : "";
            if (F0 is not { } f) return abbr + inv;
            var f0 = f >= 1000 ? Fmt.F(f / 1000, 1) + "k" : Fmt.F(f, 0);
            return (t == FilterType.PeakEq ? $"EQ {f0} {Fmt.F(Gain, 1, true)}" : $"{abbr} {f0}") + inv;
        }
    }
}

public sealed partial class MainWindow
{
    Canvas ov = null!;
    TextBlock ovInfo = null!;
    Canvas rc = null!;
    Plot rplot = null!;
    readonly List<(CheckBox Box, int K)> showOut = new();
    Canvas t1Path = null!, t1Plot = null!;
    TextBlock t1Note = null!;
    Table tvT1Lines = null!, tvT1Diff = null!, tvT1Pre = null!, tvT1Steps = null!;
    T1Params? t1;
    TextBlock lblVariant = null!;
    Table tvMap = null!, tvLvl = null!;
    ComboBox dacDb = null!;

    // ------------------------------------------------------------- helpers --
    List<FRow> Rows()
    {
        bool delay = Has("delay2");
        return Bank.DecodeFilters(Blocks, Fs).Concat(Bank.DecodeTailFilters(Blocks, Fs))
            .Select(r => new FRow(r, delay && r.N is >= 36 and <= 39)).ToList();
    }

    static string OutputName(int k, OutputLabel? x)
    {
        if (x == null) return $"Output {k}";
        if (x.Role == "stumm" && string.IsNullOrWhiteSpace(x.Speaker)) return $"Unused ({k})";
        var name = SpeakerOrRole(x);
        return name.Length > 0 ? $"{name} ({k})" : $"Output {k}";
    }

    static string SpeakerOrRole(OutputLabel? x)
    {
        if (x == null) return "";
        var sp = x.Speaker.Trim();
        return sp.Length > 0 ? Names.Display(Fmt.Title(sp)) : Names.Display(x.Role);
    }

    string OutName(int k) => _outNames.TryGetValue(k, out var n) ? n : $"Output {k}";

    /// <summary>Role and speaker per output from the coding.</summary>
    List<OutputLabel> Labels(bool original = false)
    {
        if (!HaveBank) return [];
        return Mapping.StudioLabels(original && HaveBaseBank ? Baseline : Blocks, Fs);
    }

    void RefreshOutNames()
    {
        var labels = Labels(original: true).ToDictionary(x => x.Output);
        _outNames = labels.Count > 0 ? Enumerable.Range(0, Bank.NOut).ToDictionary(k => k, k => OutputName(k, labels.GetValueOrDefault(k))) : new();
        foreach (var (box, k) in showOut) box.Content = OutName(k);
        for (int k = 0; k < dlFineLbl.Count; k++) dlFineLbl[k].Text = OutName(k);
        int cur = Math.Max(gdRef.SelectedIndex, 0);
        _suppressGd = true;
        gdRef.Items.Clear();
        gdRef.Items.Add("absolute");
        for (int k = 0; k < Bank.NOut; k++) gdRef.Items.Add($"relative to {OutName(k)}");
        gdRef.SelectedIndex = cur;
        _suppressGd = false;
    }

    /// <summary>Edits made here keep the filter bank CRC valid; a wrong CRC that came with the data stays (Write asks).</summary>
    void KeepCrc()
    {
        var r = Bank.CheckCrc(Blocks);
        if (!HaveBank || !HaveBaseBank || r == null || r.Value.Calc == r.Value.Stored) return;
        var rb = Bank.CheckCrc(Baseline)!.Value;
        if (rb.Calc != rb.Stored) return;
        var (o, n) = Bank.FixCrc(Blocks)!.Value;
        Log($"Filter bank CRC {Fmt.Hx(o, 6)} -> {Fmt.Hx(n, 6)} updated after the edit.");
    }

    void RefreshViews()
    {
        RefreshOutNames();
        tvBlocks.Fill(Blocks.Numbers.Select(n => Table.R(n.ToString(), [$"{n:X2}  (0x{n:X2}00)", Blocks[n].Length.ToString(), Hex.Upper(Blocks[n])])));
        lblBlocks.Text = $"{Blocks.Count} blocks, {Blocks.Blocks.Sum(kv => kv.Value.Length)} data bytes";
        KeepCrc();
        RefreshDynamics();
        var r = Bank.CheckCrc(Blocks);
        if (r == null) { lblCrc.Text = "CRC: range incomplete"; lblCrc.Foreground = Muted; }
        else if (r.Value.Calc == r.Value.Stored) { lblCrc.Text = $"● CRC {Fmt.Hx(r.Value.Stored, 6)} OK"; lblCrc.Foreground = Ok; }
        else { lblCrc.Text = $"● CRC mismatch: {Fmt.Hx(r.Value.Stored, 6)}, correct {Fmt.Hx(r.Value.Calc, 6)}"; lblCrc.Foreground = Err; }
        if (Device.FaultsFromBlocks(Blocks) is { } faults) ShowFaults(faults, "loaded backup, blocks 10/11", live: false);
        var mods = HaveBaseBank && HaveBank ? Bank.DiffRecords(Blocks, Baseline).ToHashSet() : [];
        var rowsOut = new List<Row>();
        if (HaveBank)
        {
            var graph = Bank.SignalGraph(Blocks);
            foreach (var f in Rows())
            {
                string outs, src;
                var rr = f.R;
                if (rr.Tag is { } t)
                {
                    outs = rr.Outputs.Count > 0 ? string.Join(',', rr.Outputs) : "none";
                    src = $"{rr.Src} ({t.Src:X2})";
                }
                else if ((rr.Role ?? "").StartsWith("Summen"))
                {
                    var o = graph.Where(g => g.Source.IsSum).Select(g => g.Output.ToString()).ToList();
                    outs = o.Count > 0 ? string.Join(',', o) : "none";
                    src = Names.Display(rr.Role);
                }
                else
                {
                    var b = Bank.BassPath(Blocks)!.Value;
                    outs = $"+{b.Targets.Item1},{b.Targets.Item2}";
                    src = Names.Display(rr.Role);
                }
                rowsOut.Add(Table.R(f.N.ToString(), [
                    f.N.ToString(), $"0x{rr.Eeprom:X4}", rr.Tag is { } tg ? tg.Tag1.ToString("X2") : "-", src, outs,
                    f.Type == FilterType.Empty ? "unused" : f.TypeText,
                    f.F0 is { } f0 && f0 != 0 ? Fmt.F(f0, 1) : "", f.Q is { } q && q != 0 ? Fmt.F(q, 2) : "",
                    f.Type == FilterType.PeakEq ? Fmt.F(f.Gain, 2, true) : "",
                    string.Join(' ', rr.Coeff.ToArray().Select(v => Fmt.F(v, 5, true)))], mods.Contains(f.N), outs == "none"));
            }
        }
        tvFilt.Fill(rowsOut);
        var lv = new List<Row>();
        if (HaveBank)
        {
            var bse = HaveBaseBank ? Bank.DacLevels(Baseline).ToDictionary(c => c.K, c => c.Raw) : new();
            foreach (var c in Bank.DacLevels(Blocks))
            {
                int off = Bank.LevelBase + 2 * c.K;
                int adr = 0x4700 + off / 16 * 0x100 + off % 16;
                bool changed = bse.TryGetValue(c.K, out var raw) && raw != c.Raw;
                lv.Add(Table.R(c.K.ToString(), [c.K.ToString(), $"{c.Chip} / {c.Reg}", $"0x{adr:X4}", $"0x{c.Raw:X4}",
                                                c.Db != 0 ? $"-{c.Db} dB" : "0 dB", changed ? "changed" : ""], changed));
            }
        }
        tvLvl.Fill(lv);
        int nMod = mods.Count + (HaveBaseBank && HaveBank ? Bank.DiffPairs(Blocks, Baseline).Count : 0);
        if (nMod > 0) lblBlocks.Text += $"  — {nMod} change(s) against the loaded state";
        RefreshMapping();
        RefreshRouting();
        RefreshTarget1();
        RefreshTiming();
        RefreshCoding();
        RefreshLoudness();
        DrawOverview();
        DrawResponse();
        ApplyProfile();
        RefreshDelay2();
        RefreshMixer();
    }

    // ------------------------------------------------------------ overview --
    void BuildOverview()
    {
        ov = new Canvas { Background = PanelBg };
        var sv = new ScrollViewer
        {
            Content = ov, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        ovInfo = Text("Click a filter: details. Double-click: filter editor. Click an output: frequency response.");
        var dp = new DockPanel();
        var info = new Border { Child = ovInfo, Padding = new Thickness(4, 6, 4, 6) };
        DockPanel.SetDock(info, Dock.Bottom);
        dp.Children.Add(info);
        dp.Children.Add(sv);
        AddTab("Signal flow", Pad(dp));
    }

    void Box(Canvas c, double x, double y, double w, double h, string title, string sub, Brush fill, Action? click = null)
    {
        var r = Draw.Rect(c, x, y, w, h, fill, LineBr);
        var a = Draw.Label(c, x + 8, y + 11, title, Fg, FontB, bold: true);
        var b = Draw.Label(c, x + 8, y + h - 10, sub, Muted, FontS);
        if (click != null)
            foreach (var e in new FrameworkElement[] { r, a, b })
            {
                e.Cursor = Cursors.Hand;
                e.MouseLeftButtonDown += (_, _) => click();
            }
    }

    void Chip(Canvas c, double x, double y, double w, double h, FRow f, bool modified, bool selected)
    {
        var col = TypeColor(f.Type);
        var els = new List<FrameworkElement>
        {
            Draw.Rect(c, x, y, w, h, Ui.Chip, selected ? Accent : modified ? Warn : col, selected ? 3 : 2),
            Draw.Rect(c, x, y, 5, h, col, null),
            Draw.Label(c, x + 12, y + 11, $"bq{f.N}", Muted, FontS),
            Draw.Label(c, x + 12, y + 24, f.Short, Fg, FontS),
        };
        int n = f.N;
        foreach (var e in els)
        {
            e.Cursor = Cursors.Hand;
            e.MouseLeftButtonDown += (_, ev) =>
            {
                if (ev.ClickCount == 2) OpenEditor(n);
                else SelectFilter(n);
                ev.Handled = true;
            };
        }
    }

    void DrawOverview()
    {
        var c = ov;
        c.Children.Clear();
        if (!HaveBank)
        {
            Draw.Label(c, 40, 40, "No complete filter bank loaded (blocks 47..7D).", Muted, FontB, bold: true, top: true);
            c.Width = 600; c.Height = 200;
            return;
        }
        var rows = Rows().ToDictionary(f => f.N);
        var graph = Bank.SignalGraph(Blocks);
        var mods = HaveBaseBank ? Bank.DiffRecords(Blocks, Baseline).ToHashSet() : [];
        double rh = 52, top = 56, chipW = 104, chipH = 34, gap = 12;
        double xIn = 16, wIn = 128, xSrc = 200, wSrc = 128, xChain = xSrc + wSrc + 34;
        int longest = graph.Select(o => o.Chain.Count + (o.Source.IsSum ? 6 : 0)).DefaultIfEmpty(1).Max();
        longest = Math.Max(longest, 1);
        double xOut = xChain + longest * (chipW + gap) + 20, wOut = 250;
        var labels = Labels().ToDictionary(x => x.Output);
        foreach (var (x, t) in new[] { (xIn, "INPUT"), (xSrc, "ROUTING"), (xChain, "FILTER CHAIN"), (xOut, "OUTPUT") })
            Draw.Label(c, x, 22, t, Muted, FontS);
        string[] inputs = ["rx0", "rx1", "rx2", "rx3", "sum0", "sum1", "null"];
        var pos = new Dictionary<string, Point>();
        double span = rh * Bank.NOut, step = span / inputs.Length;
        var hd = Timing.RearDelay(Blocks, Fs);
        var late = hd is { Samples: > 0 } ? $" +{Fmt.F(hd.Ms, 2)} ms" : "";
        // sum path: words 0/1, or (block 42 byte 2 bit 1 = 0) the delayed words 2/3
        var (sa, sb) = hd == null || hd.SumFront != false ? ("rx0", "rx1") : ("rx2", "rx3");
        for (int i = 0; i < inputs.Length; i++)
        {
            var name = inputs[i];
            double y = top + step * i + step / 2 - 18;
            var label = name switch { "sum0" => "Sum A", "sum1" => "Sum B", "null" => "muted", _ => name };
            var sub = name switch
            {
                "rx0" => "RX word 0", "rx1" => "RX word 1", "rx2" => "Word 2" + late, "rx3" => "Word 3" + late,
                "sum0" => $"{sa} · 6 biquads", "sum1" => $"{sb} · 6 biquads", _ => "Pool 58",
            };
            Box(c, xIn, y, wIn, 36, label, sub, B(name.StartsWith("rx") ? "#2b3a4f" : name != "null" ? "#33303f" : "#2a2d35"));
            pos[name] = new Point(xIn + wIn, y + 18);
        }
        foreach (var o in graph)
        {
            int k = o.Output;
            double y = top + rh * k;
            var col = OutColors[k];
            var src = o.Source;
            var rootSrc = src.Kind == SourceKind.Loop ? "Schleife" : src.RootName;
            if (pos.TryGetValue(rootSrc, out var p0))
            {
                var path = new Path
                {
                    Stroke = col, StrokeThickness = 1.5,
                    Data = new PathGeometry([new PathFigure(p0, [new BezierSegment(new Point(p0.X + 60, p0.Y),
                        new Point(xSrc - 60, y + chipH / 2), new Point(xSrc, y + chipH / 2), true)], false)]),
                };
                c.Children.Add(path);
            }
            var srcHead = src.Kind == SourceKind.Channel ? Bank.PoolName(src.Pool) : src.Text;
            Box(c, xSrc, y, wSrc, chipH, Names.Display(srcHead), src.IsNull ? "muted" : $"<- {Names.Display(rootSrc)}", Panel2);
            double x = xChain, prev = xSrc + wSrc;
            var chain = (src.IsSum ? Enumerable.Range(Bank.NRec, 6) : []).Concat(o.Chain);
            foreach (int n in chain)
            {
                Draw.Line(c, prev, y + chipH / 2, x, y + chipH / 2, LineBr, 2);
                Chip(c, x, y, chipW, chipH, rows[n], mods.Contains(n), n == Selected);
                prev = x + chipW;
                x += chipW + gap;
            }
            Draw.Arrow(c, prev, y + chipH / 2, xOut, LineBr);
            labels.TryGetValue(k, out var xl);
            bool muted = !src.IsNull && Bank.IsOutputMuted(Blocks, k);
            int kk = k;
            var els = new List<FrameworkElement>
            {
                Draw.Rect(c, xOut, y, wOut, chipH, B("#1f2a36"), col, 2),
                Draw.Label(c, xOut + 10, y + 11, OutName(k) + (muted ? "   (muted)" : ""), muted ? Muted : Fg, FontB, bold: true),
                Draw.Label(c, xOut + 10, y + 25, $"SDO{o.Line} · Slot {o.Slot}" + (string.IsNullOrEmpty(xl?.Pin) ? "" : $"  ·  Pin {xl!.Pin}")
                                                 + (o.Lag.Count > 0 ? "  · lag" : ""), Muted, FontS),
            };
            foreach (var e in els)
            {
                e.Cursor = Cursors.Hand;
                e.MouseLeftButtonDown += (_, _) => FocusOutput(kk);
            }
        }
        c.Width = xOut + wOut + 30;
        c.Height = top + rh * Bank.NOut + 20;
    }

    void SelectFilter(int n)
    {
        Selected = n;
        var f = Rows().First(r => r.N == n);
        var outs = f.R.Outputs.Count > 0 ? string.Join(',', f.R.Outputs) : "none";
        var q = f.Q is { } qq && qq != 0 ? $"  Q_pole {Fmt.F(qq, 2)}" : "";
        var f0 = f.F0 is { } ff && ff != 0 ? $"  f0 {Fmt.F(ff, 1)} Hz" : "";
        var g = f.Type == FilterType.PeakEq ? $"  {Fmt.F(f.Gain, 2, true)} dB" : "";
        ovInfo.Text = $"bq{n}: {f.TypeText}{f0}{q}{g}  ·  source {f.R.Src}  ·  output {outs}  ·  double-click to edit";
        tvFilt.Select(n.ToString());
        DrawOverview();
        DrawResponse();
    }

    void FocusOutput(int k)
    {
        foreach (var (box, i) in showOut) box.IsChecked = i == k;
        ShowTab("Response");
        DrawResponse();
    }

    // ------------------------------------------------------------ response --
    void BuildResponse()
    {
        var side = new StackPanel { Margin = new Thickness(4, 4, 12, 4), Width = 200 };
        side.Children.Add(Head("Outputs"));
        for (int k = 0; k < Bank.NOut; k++)
        {
            var cb = new CheckBox { Content = $"Output {k}", IsChecked = true, Margin = new Thickness(0, 2, 0, 0) };
            cb.Click += (_, _) => DrawResponse();
            showOut.Add((cb, k));
            side.Children.Add(Row(new Rectangle { Width = 14, Height = 4, Fill = OutColors[k], Margin = new Thickness(0, 0, 6, 0) }, cb));
        }
        side.Children.Add(Btn("All", () => SetAllOutputs(true)).M(0, 8, 0));
        side.Children.Add(Btn("None", () => SetAllOutputs(false)).M(0, 2, 0));
        side.Children.Add(Note("Filter chains only (sum path included). Without runtime level X:$7D, DAC level and fixed DSP gain. " +
                               "Dashed: selected filter alone.").M(0, 14));
        rc = new Canvas { Background = PanelBg, ClipToBounds = true };
        rplot = new Plot(rc);
        rc.SizeChanged += (_, _) => DrawResponse();
        var dp = new DockPanel();
        DockPanel.SetDock(side, Dock.Left);
        dp.Children.Add(side);
        dp.Children.Add(rc);
        AddTab("Response", Pad(dp));
    }

    void SetAllOutputs(bool val)
    {
        foreach (var (box, _) in showOut) box.IsChecked = val;
        DrawResponse();
    }

    double[] PlotFreqs(int stride = 1) => Freqs.Where((f, i) => i % stride == 0 && f < Fs / 2).ToArray();

    void DrawResponse()
    {
        if (rplot == null || !rc.IsLoaded && rc.ActualWidth == 0) return;
        var p = rplot;
        p.Grid();
        if (!HaveBank) return;
        var freqs = PlotFreqs();
        var graph = Bank.SignalGraph(Blocks);
        foreach (var (box, k) in showOut)
        {
            if (box.IsChecked != true || graph[k].Source.IsNull) continue;
            p.Curve(freqs, Biquad.ChainResponseDb(Bank.OutputChainCoeffs(Blocks, k), freqs, Fs), OutColors[k]);
        }
        if (Selected is int sel)
        {
            p.Curve(freqs, Biquad.ChainResponseDb([Bank.FilterCoeffs(Blocks, sel)], freqs, Fs), Fg, 1, [4, 3]);
            Draw.Label(rc, p.Size.W - 20, 24, $"dashed: bq{sel} alone", Fg, FontS, 1);
        }
        Draw.Label(rc, p.Ml + 8, 24, $"fs = {Fmt.G(Fs)} Hz", Muted, FontS);
    }

    // ------------------------------------------------------------ surround --
    void BuildTarget1()
    {
        t1Path = new Canvas { Height = 124, Background = PanelBg, ClipToBounds = true };
        t1Path.SizeChanged += (_, _) => DrawT1Path();
        t1Note = Note("");
        tvT1Lines = new Table([("y", "Y address", 80), ("n", "Samples", 90), ("ms", "ms", 70)]);
        tvT1Diff = new Table([("y", "Y address", 80), ("v", "Value", 80), ("db", "dB", 70)]);
        tvT1Pre = new Table([("name", "Preset", 170), ("d1", "Damp Y:$CE", 95), ("d2", "Damp Y:$CF", 95), ("mix", "Mix Y:$C3..$C5", 160), ("pre", "Line 0 Y:$AB", 120)]);
        tvT1Steps = new Table([("k", "Step", 50), ("df", "Dry front", 95), ("dr", "Dry rear", 95), ("wf", "Wet front", 95), ("wr", "Wet rear", 95), ("fx", "Y:$AA", 70)]);
        t1Plot = new Canvas { Background = PanelBg, MinHeight = 80, ClipToBounds = true };
        t1Plot.SizeChanged += (_, _) => DrawT1Plot();
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        UIElement Titled(string title, UIElement body)
        {
            var dp = new DockPanel { Margin = new Thickness(0, 0, 10, 8) };
            var h = Head(title);
            DockPanel.SetDock(h, Dock.Top);
            dp.Children.Add(h);
            dp.Children.Add(body);
            return dp;
        }
        void Put(UIElement e, int r, int c, int rs = 1)
        {
            Grid.SetRow(e, r); Grid.SetColumn(e, c); Grid.SetRowSpan(e, rs);
            grid.Children.Add(e);
        }
        Put(Titled("Delay lines (block 12)", tvT1Lines.View), 0, 0, 2);
        Put(Titled("Diffusor coefficients (block 13)", tvT1Diff.View), 0, 1, 2);
        tvT1Pre.View.Height = 130;
        Put(Titled("Presets (block 14 ff., select RAM $2FC)", tvT1Pre.View), 0, 2);
        var right = new DockPanel();
        var steps = Titled("Surround steps (blocks 16-19, step RAM $2FA / $2F9)", tvT1Steps.View);
        tvT1Steps.View.Height = 218;
        DockPanel.SetDock(steps, Dock.Top);
        right.Children.Add(steps);
        right.Children.Add(t1Plot);
        Put(right, 1, 2);
        var dp2 = new DockPanel();
        DockPanel.SetDock(t1Path, Dock.Top);
        DockPanel.SetDock(t1Note, Dock.Top);
        dp2.Children.Add(t1Path);
        dp2.Children.Add(t1Note.M(0, 0, 0, 6));
        dp2.Children.Add(grid);
        AddTab("Surround", Pad(dp2));
    }

    void RefreshTarget1()
    {
        t1 = Target1.Params(Blocks, Fs);
        if (t1 == null)
        {
            foreach (var tv in new[] { tvT1Lines, tvT1Diff, tvT1Pre, tvT1Steps }) tv.Fill([]);
            t1Note.Text = "Blocks 12..1A (internal manufacturer data) not loaded. A device read or a complete backup contains them.";
            DrawT1Plot();
            return;
        }
        t1Note.Text = "Read-only. Manufacturer data in the MCU EEPROM (not part of the BMW coding), loaded via 38:BCA8/BD0E/B651/B696. " +
                      $"Times at fs = {Fmt.G(Fs)} Hz (crystal 11.2896 MHz). Control bits = X:$12, set by the MCU at runtime.";
        int i = 0;
        tvT1Lines.Fill(t1.Lines.Select(x => Table.R((i++).ToString(), [$"Y:${x.Y:X2}", x.Samples.ToString(), Fmt.F(x.Ms, 1)])));
        tvT1Diff.Fill(t1.Diffusors.Select(x => Table.R((i++).ToString(), [$"Y:${x.Y:X2}", Fmt.F(x.Value, 3), Fmt.Db(Target1.Db20(x.Value))])));
        tvT1Pre.Fill(t1.Presets.Select(p => Table.R((i++).ToString(), [p.Name, Fmt.F(p.Damp1, 3), Fmt.F(p.Damp2, 3),
                                                                        string.Join(" / ", p.Mix.Select(m => Fmt.F(m, 2))), $"{p.Line0} ({Fmt.F(p.Line0Ms, 0)} ms)"])));
        tvT1Steps.Fill(t1.Steps.Select(st => Table.R((i++).ToString(), new[] { st.Step.ToString() }
            .Concat(new[] { st.DryFront, st.DryRear, st.WetFront, st.WetRear }.Select(v => v != 0 ? $"{Fmt.Db(Target1.Db20(v))} dB" : "off"))
            .Append(Fmt.F(st.Effect, 2)))));
        DrawT1Plot();
    }

    void DrawT1Path()
    {
        var c = t1Path;
        c.Children.Clear();
        double w = Math.Max(c.ActualWidth, 600);
        int n = Target1.SignalPath.Length;
        double gap = 14, bw = (w - 32 - gap * (n - 1)) / n, x = 16;
        Draw.Label(c, 16, 12, "SIGNAL PATH DSP 1  (radio  ->  DSP 1  ->  DSP 2)", Muted, FontS);
        for (int i = 0; i < n; i++)
        {
            var (title, detail, bit) = Target1.SignalPath[i];
            var col = bit == null ? Accent : OutColors[(i + 2) % OutColors.Length];
            Draw.Rect(c, x, 26, bw, 90, Ui.Chip, col, 2);
            Draw.Label(c, x + 8, 40, title, Fg, FontB, bold: true);
            Draw.Label(c, x + 8, 54, detail, Muted, FontS, maxWidth: bw - 14, top: true);
            if (bit != null) Draw.Label(c, x + bw - 6, 40, $"Bit {bit}", col, FontS, 1);
            if (i < n - 1) Draw.Arrow(c, x + bw, 71, x + bw + gap, LineBr);
            x += bw + gap;
        }
    }

    void DrawT1Plot()
    {
        var c = t1Plot;
        c.Children.Clear();
        if (t1 == null) return;
        double w = Math.Max(c.ActualWidth, 300), h = Math.Max(c.ActualHeight, 60);
        double ml = 44, mr = 120, mt = 10, mb = 22, lo = -24, hi = 0;
        Draw.Rect(c, ml, mt, w - mr - ml, h - mb - mt, PanelBg, LineBr);
        Point XY(double k, double db)
        {
            db = Math.Max(lo, Math.Min(hi, db));
            return new Point(ml + (w - ml - mr) * k / 7, mt + (h - mt - mb) * (hi - db) / (hi - lo));
        }
        int step = h - mt - mb >= 90 ? 6 : 12;
        for (int db = 0; db >= -24; db -= step)
        {
            double y = XY(0, db).Y;
            Draw.Line(c, ml, y, w - mr, y, Ui.GridBr);
            Draw.Label(c, ml - 6, y, db.ToString(), Muted, FontS, 1);
        }
        for (int k = 0; k < 8; k++) Draw.Label(c, XY(k, lo).X, h - mb + 10, k.ToString(), Muted, FontS, 0.5);
        var series = new (Func<T1Step, double> Get, string Label)[]
        {
            (s => s.DryFront, "Dry front"), (s => s.DryRear, "Dry rear"), (s => s.WetFront, "Wet front"), (s => s.WetRear, "Wet rear"),
        };
        for (int i = 0; i < series.Length; i++)
        {
            var pts = new PointCollection();
            foreach (var st in t1.Steps)
                if (series[i].Get(st) != 0) pts.Add(XY(st.Step, Target1.Db20(series[i].Get(st))));
            if (pts.Count >= 2) c.Children.Add(new Polyline { Points = pts, Stroke = OutColors[i], StrokeThickness = 2 });
            Draw.Label(c, w - mr + 8, mt + 6 + Math.Min(16, (h - mt - 6) / 4) * i, series[i].Label, OutColors[i], FontS);
        }
    }

    // ------------------------------------------------------------- outputs --
    void BuildMapping()
    {
        lblVariant = Note("");
        tvMap = new Table([("o", "Output", 220), ("mute", "Mute", 60), ("tx", "Line/Slot", 90), ("role", "Role", 110), ("band", "Passband", 120), ("spk", "Speaker", 260)], center: 1);
        tvMap.View.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (tvMap.HitCell(e) is { Col: "mute" } h) ToggleMute(int.Parse(h.Key));
        };
        var sp = new DockPanel();
        DockPanel.SetDock(lblVariant, Dock.Top);
        sp.Children.Add(lblVariant.M(0, 0, 0, 6));
        var note = Note("Click the Mute column to mute or unmute an output (numerator of its own chain record = 0; routing kept). " +
                        "Live via 1C 22 or Write.\nRole and speaker follow from the coding: role from the passband of the filter chain " +
                        "(-6 dB), position from the channel flags (front/rear, side A = left). Confirmed in the vehicle for all 10 outputs " +
                        "(DSP report section 25).");
        DockPanel.SetDock(note, Dock.Bottom);
        sp.Children.Add(note.M(0, 8));
        sp.Children.Add(tvMap.View);
        AddTab("Outputs", Pad(sp));
    }

    void RefreshMapping()
    {
        var bse = HaveBaseBank ? Baseline : Blocks;
        var variant = HaveBank ? Bank.DetectVariant(bse) : null;
        var veh = HaveBank ? Mapping.VehicleFromCoding(bse) : null;
        lblVariant.Text = (variant != null ? $"C02 data set '{variant.ToLowerInvariant()}'" : "no BMW reference bank")
                          + (veh != null ? $" · vehicle from the coding: {veh}" : "");
        if (!HaveBank) { tvMap.Fill([]); return; }
        var graph = Bank.SignalGraph(Blocks).ToDictionary(o => o.Output);
        tvMap.Fill(Labels(original: true).Select(x =>
        {
            var o = graph[x.Output];
            var band = x.Band is { } b ? $"{Fmt.F(b.Lo, 0)}-{Fmt.F(b.Hi, 0)} Hz" : "-";
            bool muted = !o.Source.IsNull && Bank.IsOutputMuted(Blocks, x.Output);
            var cell = muted ? "muted" : !o.Source.IsNull ? "—" : "";
            return Table.R(x.Output.ToString(), [OutName(x.Output), cell, $"SDO{o.Line} / {o.Slot}", Names.Display(x.Role), band, Names.Display(x.Speaker)],
                           fg: muted ? Err : x.Role == "stumm" ? Muted : Fg);
        }));
    }

    void ToggleMute(int k)
    {
        if (!NeedData() || Bank.SignalGraph(Blocks)[k].Source.IsNull) return;
        try
        {
            if (Bank.IsOutputMuted(Blocks, k))
            {
                Bank.UnmuteOutput(Blocks, Baseline, k);
                Log($"Output {k} unmuted.");
            }
            else
            {
                Bank.MuteOutput(Blocks, k);
                Log($"Output {k} muted (chain record numerator = 0).");
            }
        }
        catch (ArgumentException e)
        {
            Dialogs.Error(this, "Mute", e.Message);
            return;
        }
        RefreshViews();
    }

    // ---------------------------------------------------------- DAC levels --
    void BuildLevels()
    {
        tvLvl = new Table([("k", "Channel", 60), ("chip", "Converter / register", 150), ("adr", "Block:Offset", 110), ("raw", "Raw", 80), ("db", "Attenuation", 220), ("st", "State", 120)]);
        tvLvl.View.MouseDoubleClick += (_, e) =>
        {
            if (tvLvl.HitCell(e) is { Col: "db" } h) EditLevel(int.Parse(h.Key));
        };
        dacDb = Combo(Enumerable.Range(0, 61).Select(v => v.ToString()), 0, 60, editable: true);
        var row = Row(Text("Selected channel:"), dacDb.M(6, 0, 6).Tip("0..60 dB; stored as value × 1000 at 73:00 ff."), Text("dB attenuation"),
                      Btn("Set", SetDac, tip: "Set the attenuation of the selected channel (local edit; live via 1C 11).").M(8));
        var note = Note("Double-click the Attenuation column to edit one channel (0..60 dB). Values from 73:00 = hardware volume of the two " +
                        "converters (SPI, registers 2..7), not the DSP. Value/1000 = dB attenuation, 0 = 0 dB, 60 = mute.\n" +
                        "Proven for all 12 channels: both senders (38:8621/38:867C) use table 3E:4009; AD1836/AD1833 datasheet = 1023 linear steps, 60 dB.\n" +
                        "Channel k = DSP output k if SDO0 drives the AD1836 and SDO1 the AD1833 (slot order matches, trace not checked).");
        var sp = new DockPanel();
        DockPanel.SetDock(note, Dock.Bottom);
        DockPanel.SetDock(row, Dock.Bottom);
        sp.Children.Add(note.M(0, 8));
        sp.Children.Add(row.M(0, 8));
        sp.Children.Add(tvLvl.View);
        AddTab("Volumes", Pad(sp));
    }

    void SetDac()
    {
        if (!NeedData()) return;
        if (tvLvl.SelectedInt is not int k) { Dialogs.Info(this, "Note", "Select a channel 0..11."); return; }
        try
        {
            double db = ParseD(dacDb.Text);
            Bank.SetDacAttenuation(Blocks, k, db);
            Log($"Converter channel {k} set to {Fmt.G(db)} dB attenuation.");
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            Dialogs.Error(this, "DAC levels", e.Message);
            return;
        }
        RefreshViews();
    }

    void EditLevel(int k)
    {
        if (!NeedData()) return;
        var cur = Bank.DacLevels(Blocks).FirstOrDefault(c => c.K == k);
        var val = Dialogs.Input(this, "DAC levels", $"Channel {k}: attenuation in dB (0..60)", cur?.Db.ToString() ?? "0");
        if (val == null) return;
        try
        {
            Bank.SetDacAttenuation(Blocks, k, ParseD(val));
            Log($"Converter channel {k} set to {val.Trim()} dB attenuation.");
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            Dialogs.Error(this, "DAC levels", e.Message);
            return;
        }
        RefreshViews();
    }
}
