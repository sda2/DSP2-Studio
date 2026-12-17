using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Dsp2.Core;
using static Dsp2.Studio.Ui;

namespace Dsp2.Studio;

/// <summary>Expert › Dynamics: GAE map and GAL thresholds, speed compressor (DSP 1), subwoofer limiter
/// (DSP 2) and the bass/treble distribution. Manufacturer data, not in the BMW coding file
/// (research report LIMITER_GAE_2026-12-04 (not published)).</summary>
public sealed partial class MainWindow
{
    ComboBox dySet = null!;
    TextBlock dyActive = null!, dyCompInfo = null!, dyLimInfo = null!, dyBlocks = null!;
    readonly TextBox[,] dyCells = new TextBox[Dynamics.MapRows, Dynamics.MapCols];
    readonly TextBox[] dyGal = new TextBox[6];
    TextBox dyThr0 = null!, dyThr = null!, dyAtk = null!, dyRel = null!;
    readonly CheckBox[] dyMask = new CheckBox[4];
    TextBox dyLimLvl = null!, dyLimGain = null!, dyLimAtk = null!, dyLimRel = null!;
    TextBox dyBassHz = null!, dyTrebHz = null!;
    readonly TextBox[] dyBass = new TextBox[7], dyTreb = new TextBox[7];
    bool _dyBusy;
    ScrollViewer dyScroll = null!;

    void BuildDynamics()
    {
        var p = new StackPanel { Margin = new Thickness(4) };

        // ---------------------------------------------------------------- GAE --
        p.Children.Add(Head("Speed-dependent loudness (GAE)"));
        p.Children.Add(Note("Extra bass boost (loudness) in dB by speed and volume, at most 20 dB. The device uses the set " +
                            "selected by GAE_TABELLE (45:0D); set 0 is the fallback in the internal EEPROM. " +
                            "Column 1 → 10 follows the volume (direction not proven). Type a value and press Enter.").M(0, 2, 0, 6));
        dySet = Combo(["0 · internal fallback", "1", "2", "3"], 2, 160);
        dySet.SelectionChanged += (_, _) => { if (!_dyBusy) RefreshDynamics(); };
        dyActive = Text("", Muted, FontS);
        dyBlocks = Text("", Muted, FontS);
        p.Children.Add(Row(Text("Show set ", Fg, FontS), dySet, dyActive.M(12), dyBlocks.M(12)).M(0, 0, 0, 6));

        var g = new Grid();
        for (int c = 0; c <= Dynamics.MapCols; c++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int r = 0; r <= Dynamics.MapRows; r++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Cell(UIElement e, int r, int c) { Grid.SetRow(e, r); Grid.SetColumn(e, c); g.Children.Add(e); }
        Cell(Text("km/h", Muted, FontS), 0, 0);
        for (int c = 0; c < Dynamics.MapCols; c++)
            Cell(new TextBlock { Text = $"{c + 1}", Foreground = Muted, FontSize = FontS, HorizontalAlignment = HorizontalAlignment.Center }, 0, c + 1);
        for (int r = 0; r < Dynamics.MapRows; r++)
        {
            Cell(Text($"{Dynamics.RowSpeed(r)}", Muted, FontS).M(0, 0, 8), r + 1, 0);
            for (int c = 0; c < Dynamics.MapCols; c++)
            {
                int rr = r, cc = c;
                var tb = new TextBox { Width = 50, Margin = new Thickness(1), TextAlignment = TextAlignment.Center, FontSize = FontS, Padding = new Thickness(0, 1, 0, 1) };
                tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) MapCellDone(rr, cc); };
                tb.LostFocus += (_, _) => MapCellDone(rr, cc);
                dyCells[r, c] = tb;
                Cell(tb, r + 1, c + 1);
            }
        }
        p.Children.Add(g);
        p.Children.Add(Row(
            Btn("All 0 dB", () => MapEdit("GAE map", _ => new byte[Dynamics.MapBytes].Select(_ => (byte)110).ToArray(), "all 0 dB"),
                tip: "No speed-dependent boost from this set (every byte 110)."),
            Btn("Scale …", ScaleMap, tip: "Multiplies every boost of this set by a factor."),
            Btn("Revert set", RevertSet, tip: "Takes this set from the loaded state.")).M(0, 6, 0, 10));

        p.Children.Add(Head("Speed-dependent volume (GAL) thresholds"));
        p.Children.Add(Note("Per GAL step (GAL_DEFAULT or radio): speeds in km/h at which the volume goes up by one more step. " +
                            "Fixed number of values per step; ascending.").M(0, 2, 0, 6));
        var gg = new Grid();
        gg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        gg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int s = 0; s < 6; s++)
        {
            gg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            int step = s + 1;
            var l = Text($"Step {step} ({Dynamics.GalRowLen[s]})", Muted, FontS).M(0, 0, 8);
            var tb = Entry("", 620);
            tb.Margin = new Thickness(1);
            tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) GalDone(step); };
            tb.LostFocus += (_, _) => GalDone(step);
            dyGal[s] = tb;
            Grid.SetRow(l, s); Grid.SetRow(tb, s); Grid.SetColumn(tb, 1);
            gg.Children.Add(l); gg.Children.Add(tb);
        }
        p.Children.Add(gg);

        // --------------------------------------------------------- compressor --
        p.Children.Add(Head("Speed compressor (DSP 1)").M(0, 14));
        p.Children.Add(Note("Raises quiet passages as the speed rises above the threshold (block 42). Strength = (speed − threshold)/10. " +
                            "Operating mode 0 has no disable bit; threshold 255 switches it off. Mode meaning ($205, event $A0) unknown.").M(0, 2, 0, 6));
        dyThr0 = Entry("", 60); dyThr = Entry("", 60); dyAtk = Entry("", 60); dyRel = Entry("", 60);
        var maskRow = Row(Text("Off in mode", Fg, FontS).M(16, 0, 6));
        for (int i = 0; i < 4; i++)
        {
            dyMask[i] = new CheckBox { Content = $"{i + 1}", Foreground = Fg, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            maskRow.Children.Add(dyMask[i]);
        }
        p.Children.Add(Row(Text("Threshold mode 0", Fg, FontS).M(0, 0, 6), dyThr0, Text("km/h", Muted, FontS).M(4, 0, 16),
                           Text("other modes", Fg, FontS).M(0, 0, 6), dyThr, Text("km/h", Muted, FontS).M(4), maskRow));
        p.Children.Add(Row(Text("Attack", Fg, FontS).M(0, 0, 6), dyAtk, Text("ms", Muted, FontS).M(4, 0, 16),
                           Text("Release", Fg, FontS).M(0, 0, 6), dyRel, Text("ms", Muted, FontS).M(4, 0, 16),
                           Btn("Apply", ApplyCompressor, "Accent"), Btn("Switch off", CompressorOff)).M(0, 6));
        dyCompInfo = Text("", Muted, FontS);
        p.Children.Add(dyCompInfo.M(0, 4));

        // -------------------------------------------------------- sub limiter --
        p.Children.Add(Head("Subwoofer limiter (DSP 2)").M(0, 14));
        p.Children.Add(Note("Hard limiter in the summed bass path before the 6 bass filters; applies to both subwoofer outputs " +
                            "(filter bank bytes 740–754). Limit = level of the summed signal; make-up gain follows.").M(0, 2, 0, 6));
        dyLimLvl = Entry("", 60); dyLimGain = Entry("", 60); dyLimAtk = Entry("", 60); dyLimRel = Entry("", 60);
        p.Children.Add(Row(Text("Limit", Fg, FontS).M(0, 0, 6), dyLimLvl, Text("dBFS", Muted, FontS).M(4, 0, 16),
                           Text("Make-up", Fg, FontS).M(0, 0, 6), dyLimGain, Text("dB", Muted, FontS).M(4, 0, 16),
                           Text("Attack", Fg, FontS).M(0, 0, 6), dyLimAtk, Text("ms", Muted, FontS).M(4, 0, 16),
                           Text("Release", Fg, FontS).M(0, 0, 6), dyLimRel, Text("ms", Muted, FontS).M(4, 0, 16),
                           Btn("Apply", ApplyLimiter, "Accent")));
        dyLimInfo = Text("", Muted, FontS);
        p.Children.Add(dyLimInfo.M(0, 4));

        // ------------------------------------------------------- tone controls --
        p.Children.Add(Head("Radio bass / treble").M(0, 14));
        p.Children.Add(Note("Share of the radio's bass and treble control per EQ band in percent (blocks 43/44). " +
                            "Bands 80 (or MITTENFREQUENZ_BAND1), 200, 500, 1k, 2k, 5k, 12k Hz.").M(0, 2, 0, 6));
        StackPanel Curve(string name, out TextBox hz, TextBox[] boxes)
        {
            hz = Entry("", 60);
            var r = Row(Text(name, Fg, FontS).M(0, 0, 6), hz, Text("Hz", Muted, FontS).M(4, 0, 16));
            for (int i = 0; i < 7; i++) { boxes[i] = Entry("", 42); boxes[i].Margin = new Thickness(0, 0, 4, 0); r.Children.Add(boxes[i]); }
            r.Children.Add(Text("%", Muted, FontS));
            return r;
        }
        p.Children.Add(Curve("Bass  ", out dyBassHz, dyBass));
        p.Children.Add(Curve("Treble", out dyTrebHz, dyTreb).M(0, 4));
        p.Children.Add(Row(Btn("Apply", ApplyTone, "Accent")).M(0, 6));
        p.Children.Add(Note("Not tried on the device. Changes stay local until Write; the MCU recomputes the EEPROM area CRCs itself.").M(0, 14));

        dyScroll = new ScrollViewer { Content = Pad(p, 12), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AddTab("Dynamics", dyScroll);
    }

    int DySet => Math.Max(dySet.SelectedIndex, 0);

    void RefreshDynamics()
    {
        if (dySet == null) return;
        _dyBusy = true;
        try
        {
            int active = Dynamics.SelectedSet(Blocks);
            dyActive.Text = Blocks.Contains(0x45) ? $"device uses set {active}" : "block 45 not loaded";
            int set = DySet;
            dyBlocks.Text = $"blocks {Dynamics.SetBlocks(set)}";
            var map = Dynamics.ReadMap(Blocks, set);
            var bmap = Dynamics.ReadMap(Baseline, set);
            for (int r = 0; r < Dynamics.MapRows; r++)
                for (int c = 0; c < Dynamics.MapCols; c++)
                {
                    var tb = dyCells[r, c];
                    if (map == null) { tb.Text = ""; tb.IsEnabled = false; continue; }
                    tb.IsEnabled = true;
                    byte v = map[r * Dynamics.MapCols + c];
                    double db = Dynamics.DecodeDb(v);
                    tb.Text = db.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
                    tb.Background = Heat(db / Dynamics.MaxGaeDb);
                    bool mod = bmap != null && bmap[r * Dynamics.MapCols + c] != v;
                    tb.Foreground = mod ? Warn : Fg;
                    tb.ToolTip = $"{Dynamics.RowSpeed(r)} km/h, column {c + 1}: byte {v} = {db:0.00} dB";
                }
            var gal = Dynamics.ReadGal(Blocks, set);
            for (int s = 0; s < 6; s++)
            {
                dyGal[s].IsEnabled = gal != null;
                dyGal[s].Text = gal == null ? "" : string.Join(", ", Dynamics.GalRow(gal, s + 1));
            }

            var cp = Dynamics.ReadCompressor(Blocks);
            foreach (var e in new Control[] { dyThr0, dyThr, dyAtk, dyRel }) e.IsEnabled = cp != null;
            if (cp != null)
            {
                dyThr0.Text = cp.Threshold0.ToString(); dyThr.Text = cp.Threshold.ToString();
                for (int i = 0; i < 4; i++) dyMask[i].IsChecked = (cp.Mask & (1 << i)) != 0;
                dyAtk.Text = Ms(Dynamics.CoeffToMs(cp.Attack, Fs)); dyRel.Text = Ms(Dynamics.CoeffToMs(cp.Release, Fs));
                dyCompInfo.Text = cp.Off ? "Compressor off." :
                    $"Raw: attack {cp.Attack:X6}, release {cp.Release:X6}, mask {cp.Mask:X2}. At 130 km/h strength {Math.Max(0, (130 - cp.Threshold0) / 10)} in mode 0.";
            }
            else dyCompInfo.Text = "Block 42 not loaded.";

            var lim = Dynamics.ReadLimiter(Blocks);
            foreach (var e in new Control[] { dyLimLvl, dyLimGain, dyLimAtk, dyLimRel }) e.IsEnabled = lim != null;
            if (lim != null)
            {
                dyLimLvl.Text = Fmt.F(lim.LimitDb, 1); dyLimGain.Text = Fmt.F(lim.MakeupDb, 1);
                dyLimAtk.Text = Ms(Dynamics.CoeffToMs(lim.Attack, Fs)); dyLimRel.Text = Ms(Dynamics.CoeffToMs(lim.Release, Fs));
                dyLimInfo.Text = $"Output ceiling {Fmt.F(lim.CeilingDb, 1)} dBFS before the bass filters. " +
                                 $"Raw: {lim.Release:X6} {lim.Attack:X6} {lim.Threshold:X6} {lim.Makeup:X6} {lim.Shift}.";
            }
            else dyLimInfo.Text = "Filter bank not loaded.";

            var t = Dynamics.ReadTone(Blocks);
            if (t != null)
            {
                dyBassHz.Text = t.BassHz.ToString(); dyTrebHz.Text = t.TrebleHz.ToString();
                for (int i = 0; i < 7; i++) { dyBass[i].Text = t.Bass[i].ToString(); dyTreb[i].Text = t.Treble[i].ToString(); }
            }
        }
        finally { _dyBusy = false; }
    }

    /// <summary>Coefficient from a ms field; unchanged text keeps the stored coefficient.</summary>
    int Coeff(TextBox tb, int cur) => tb.Text == Ms(Dynamics.CoeffToMs(cur, Fs)) ? cur : Dynamics.MsToCoeff(ParseD(tb.Text), Fs);

    static string Ms(double ms) => double.IsInfinity(ms) ? "∞" : ms.ToString("0.0##", System.Globalization.CultureInfo.InvariantCulture);

    static Brush Heat(double x)
    {
        x = Math.Clamp(x, 0, 1);
        Color a = Color.FromRgb(0x26, 0x2a, 0x33), b = Color.FromRgb(0xff, 0x7a, 0x30);
        var c = Color.FromRgb((byte)(a.R + (b.R - a.R) * x), (byte)(a.G + (b.G - a.G) * x), (byte)(a.B + (b.B - a.B) * x));
        var br = new SolidColorBrush(c);
        br.Freeze();
        return br;
    }

    void MapEdit(string title, Func<byte[], byte[]> change, string what)
    {
        int set = DySet;
        Edit(title, cd =>
        {
            var map = Dynamics.ReadMap(cd, set) ?? throw new ArgumentException("Table blocks are not in the loaded data.");
            Dynamics.WriteMap(cd, set, change(map));
            return $"GAE set {set}: {what}.";
        });
    }

    void MapCellDone(int r, int c)
    {
        if (_dyBusy || Blocks.Count == 0) return;
        var map = Dynamics.ReadMap(Blocks, DySet);
        if (map == null) return;
        int i = r * Dynamics.MapCols + c;
        double db;
        try { db = ParseD(dyCells[r, c].Text); }
        catch (FormatException) { RefreshDynamics(); return; }
        byte v = Dynamics.EncodeDb(db);
        if (v == map[i]) { RefreshDynamics(); return; }
        MapEdit("GAE map", m => { m[i] = v; return m; }, $"{Dynamics.RowSpeed(r)} km/h column {c + 1} = {Dynamics.DecodeDb(v):0.0} dB");
    }

    void ScaleMap()
    {
        var s = Dialogs.Input(this, "Scale GAE set", "Factor for every boost of this set (e.g. 0.5 halves, 0 = off):", "0.5");
        if (s == null) return;
        double f;
        try { f = ParseD(s); } catch (FormatException) { Dialogs.Error(this, "Scale GAE set", "Not a number."); return; }
        if (f < 0) { Dialogs.Error(this, "Scale GAE set", "Factor must not be negative."); return; }
        MapEdit("GAE map", m => m.Select(v => Dynamics.EncodeDb(Dynamics.DecodeDb(v) * f)).ToArray(), $"scaled by {f}");
    }

    void RevertSet()
    {
        int set = DySet;
        var map = Dynamics.ReadMap(Baseline, set);
        var gal = Dynamics.ReadGal(Baseline, set);
        if (map == null || gal == null) return;
        Edit("GAE set", cd => { Dynamics.WriteMap(cd, set, map); Dynamics.WriteGal(cd, set, gal); return $"GAE/GAL set {set} reverted to the loaded state."; });
    }

    void GalDone(int step)
    {
        if (_dyBusy || Blocks.Count == 0) return;
        int set = DySet;
        var gal = Dynamics.ReadGal(Blocks, set);
        if (gal == null) return;
        int[] vals;
        try { vals = dyGal[step - 1].Text.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).Select(x => (int)ParseD(x)).ToArray(); }
        catch (FormatException) { RefreshDynamics(); return; }
        if (vals.SequenceEqual(Dynamics.GalRow(gal, step))) return;
        int n = Dynamics.GalRowLen[step - 1];
        if (vals.Length != n || vals.Any(v => v is < 0 or > 255) || vals.Zip(vals.Skip(1)).Any(z => z.Second < z.First))
        {
            Dialogs.Error(this, "GAL thresholds", $"Step {step} needs {n} ascending values 0..255.");
            RefreshDynamics();
            return;
        }
        Edit("GAL thresholds", cd =>
        {
            var g = Dynamics.ReadGal(cd, set)!;
            for (int i = 0; i < n; i++) g[Dynamics.GalRowStart[step - 1] + i] = (byte)vals[i];
            Dynamics.WriteGal(cd, set, g);
            return $"GAL set {set} step {step}: {string.Join(", ", vals)} km/h.";
        });
    }

    void ApplyCompressor()
    {
        var cur = Dynamics.ReadCompressor(Blocks);
        if (cur == null) return;
        Edit("Speed compressor", cd =>
        {
            int mask = cur.Mask & 0xF0;
            for (int i = 0; i < 4; i++) if (dyMask[i].IsChecked == true) mask |= 1 << i;
            var c = cur with
            {
                Threshold0 = Ui.ParseInt0(dyThr0.Text), Threshold = Ui.ParseInt0(dyThr.Text), Mask = mask,
                Attack = Coeff(dyAtk, cur.Attack), Release = Coeff(dyRel, cur.Release),
            };
            Dynamics.WriteCompressor(cd, c);
            return $"Speed compressor: thresholds {c.Threshold0}/{c.Threshold} km/h, mask {c.Mask:X2}, attack {dyAtk.Text} ms, release {dyRel.Text} ms.";
        });
    }

    void CompressorOff()
    {
        var cur = Dynamics.ReadCompressor(Blocks);
        if (cur == null) return;
        Edit("Speed compressor", cd => { Dynamics.WriteCompressor(cd, cur with { Threshold0 = 255, Threshold = 255 }); return "Speed compressor off (thresholds 255)."; });
    }

    void ApplyLimiter()
    {
        var cur = Dynamics.ReadLimiter(Blocks);
        if (cur == null) return;
        Edit("Subwoofer limiter", cd =>
        {
            var l = Dynamics.LimiterFromDb(cur, ParseD(dyLimLvl.Text), ParseD(dyLimGain.Text), ParseD(dyLimAtk.Text), ParseD(dyLimRel.Text), Fs);
            // fields left as displayed keep their exact stored value (display rounding must not change data)
            if (dyLimLvl.Text == Fmt.F(cur.LimitDb, 1)) l = l with { Threshold = cur.Threshold };
            if (dyLimGain.Text == Fmt.F(cur.MakeupDb, 1)) l = l with { Makeup = cur.Makeup, Shift = cur.Shift };
            l = l with { Attack = Coeff(dyLimAtk, cur.Attack), Release = Coeff(dyLimRel, cur.Release) };
            Dynamics.WriteLimiter(cd, l);
            return $"Subwoofer limiter: limit {Fmt.F(l.LimitDb, 1)} dBFS, make-up {Fmt.F(l.MakeupDb, 1)} dB, ceiling {Fmt.F(l.CeilingDb, 1)} dBFS.";
        });
    }

    void ApplyTone()
    {
        var cur = Dynamics.ReadTone(Blocks);
        if (cur == null) return;
        Edit("Bass / treble", cd =>
        {
            var t = new Dynamics.ToneCurves(Ui.ParseInt0(dyBassHz.Text), dyBass.Select(b => Ui.ParseInt0(b.Text)).ToArray(),
                                            Ui.ParseInt0(dyTrebHz.Text), dyTreb.Select(b => Ui.ParseInt0(b.Text)).ToArray());
            Dynamics.WriteTone(cd, t);
            return $"Bass {t.BassHz} Hz [{string.Join(' ', t.Bass)}] %, treble {t.TrebleHz} Hz [{string.Join(' ', t.Treble)}] %.";
        });
    }
}
