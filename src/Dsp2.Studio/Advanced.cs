using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Dsp2.Core;
using Microsoft.Win32;
using static Dsp2.Studio.Ui;

namespace Dsp2.Studio;

public sealed partial class MainWindow
{
    Table tvFilt = null!, tvRout = null!, tvRrec = null!, tvBlocks = null!;
    ComboBox attDb = null!;
    CheckBox fwKeepLoader = null!;
    TextBlock lblRoute = null!, lblFlash = null!, lblFw = null!, lblFwInfo = null!, lblFaults = null!, lblValues = null!;

    static DockPanel Dock3(UIElement? top, UIElement? bottom, UIElement fill)
    {
        var dp = new DockPanel();
        if (top != null) { DockPanel.SetDock(top, Dock.Top); dp.Children.Add(top); }
        if (bottom != null) { DockPanel.SetDock(bottom, Dock.Bottom); dp.Children.Add(bottom); }
        dp.Children.Add(fill);
        return dp;
    }

    static string Hx2(int v) => "0x" + v.ToString("x2");

    // -------------------------------------------------------------- filters --
    void BuildFilters()
    {
        attDb = Combo(["-6", "-10", "-20", "-40", "-60"], 2, 60);
        var bar = Row(Btn("Edit filter …", EditSelected, "Accent", "Parametric editor for the selected record (Q3.21 coefficients, stability check, response preview)."),
                      Text("Quick test:").M(12, 0, 6), attDb, Text("dB").M(4, 0, 0),
                      Btn("Attenuate selected", AttFilter, tip: "Scale b0..b2 of the selected record by the chosen dB (local edit).").M(8),
                      Btn("Revert filter", RestoreFilterSel, tip: "Restore the selected record from the loaded state."));
        tvFilt = new Table([("n", "#", 40), ("adr", "Block:Offset", 90), ("tag", "Tag 1", 50), ("src", "Source", 110), ("out", "Output", 70),
                            ("typ", "Type", 100), ("f0", "f0 / Hz", 80), ("q", "Q_pole", 60), ("g", "Gain / dB", 70), ("k", "b0, b1, b2, a1, a2", 420)]);
        tvFilt.View.MouseDoubleClick += (_, _) => EditSelected();
        tvFilt.View.SelectionChanged += (_, _) =>
        {
            if (tvFilt.SelectedInt is int n && Selected != n) { Selected = n; DrawOverview(); }
        };
        AddTab("Filter", Pad(Dock3(null, bar.M(0, 6, 0, 0), tvFilt.View)), nbAdv);
    }

    void EditSelected()
    {
        if (!NeedData()) return;
        if (tvFilt.SelectedInt is not int n) { Dialogs.Info(this, "Note", "Select a filter."); return; }
        OpenEditor(n);
    }

    bool Reserved(int n)
    {
        if (Has("delay2") && DelayMod.ReservedRecords.Contains(n))
        {
            Dialogs.Info(this, "Reserved", $"bq{n} holds delay values (mod firmware). Use the Delay tab.");
            return true;
        }
        return false;
    }

    void OpenEditor(int n)
    {
        if (!NeedData() || Reserved(n)) return;
        new Editor(this, n).Show();
    }

    void AttFilter()
    {
        if (!NeedData()) return;
        if (tvFilt.SelectedInt is not int n) { Dialogs.Info(this, "Note", "Select a filter."); return; }
        if (Reserved(n)) return;
        if (n >= Bank.NRec) { Dialogs.Info(this, "Note", "Edit the extra biquads with \"Edit filter …\"."); return; }
        var f = Bank.DecodeFilters(Blocks, Fs)[n];
        if (f.Analysis.Type == FilterType.Empty) { Dialogs.Info(this, "Note", "This record is unused."); return; }
        if (f.Outputs.Count == 0 && !Dialogs.Ask(this, "No output path", $"Record {n} is on no output path; attenuation has no effect.\n\nAttenuate anyway?"))
            return;
        double db = ParseD((string)attDb.SelectedItem);
        try { Bank.SetFilterAttenuation(Blocks, n, db, Baseline); }
        catch (ArgumentException e) { Dialogs.Error(this, "Filter test", e.Message); return; }
        Log($"Filter {n} (source {f.Src}, output {(f.Outputs.Count > 0 ? string.Join(',', f.Outputs) : "none")}) attenuated to {Fmt.G(db)} dB.");
        RefreshViews();
    }

    void RestoreFilterSel()
    {
        if (!NeedData()) return;
        if (tvFilt.SelectedInt is not int n) { Dialogs.Info(this, "Note", "Select a filter."); return; }
        if (Reserved(n)) return;
        Bank.RestoreFilter(Blocks, Baseline, n);
        Log($"Filter {n} reverted to the loaded state.");
        RefreshViews();
    }

    // -------------------------------------------------------------- routing --
    void BuildRouting()
    {
        var top = Note("Each record (bq0..bq39) reads exactly one source; each output plays one chain end. No summing. Loops are refused. " +
                       "A record reading a higher-numbered record adds 1 sample of lag (22.7 µs). Double-click edits source or chain end. " +
                       "Not tested in the vehicle; live via 1C 20/21/22 or after Write.");
        var bar = Row();
        foreach (var (text, cmd, hint) in new (string, Action, string)[]
                 {
                     ("Set source …", RouteEditSource, "Pool index the selected record reads (source byte, tag 2)."),
                     ("Set chain end …", RouteEditOutput, "Pool index the selected output plays (routing 2)."),
                     ("Unhook", RouteUnhook, "Remove the record from its chain; readers take over its source."),
                     ("Append to output …", RouteAppend, "Insert the record at the end of an output chain."),
                     ("Bypass (b0 = 1)", RouteBypass, "Coefficients 1, 0, 0, 0, 0; routing unchanged."),
                     ("Revert routing", RouteReset, "Routing and source bytes from the loaded state; coefficients stay."),
                 })
            bar.Children.Add(Btn(text, cmd, tip: hint));
        lblRoute = Text("", wrap: true);
        tvRout = new Table([("o", "Out", 45), ("spk", "Speaker", 170), ("end", "Chain end", 80), ("chain", "Chain (input → output)", 360)]);
        tvRout.View.MouseDoubleClick += (_, _) => RouteEditOutput();
        tvRrec = new Table([("n", "Record", 60), ("src", "Source", 80), ("typ", "Filter", 120), ("out", "Outputs", 80), ("note", "Note", 160)]);
        tvRrec.View.MouseDoubleClick += (_, _) => RouteEditSource();
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition());
        var l = Dock3(Head("Outputs").M(0, 0, 0, 4), null, tvRout.View);
        var r = Dock3(Head("Records").M(0, 0, 0, 4), null, tvRrec.View);
        l.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(r, 1);
        body.Children.Add(l);
        body.Children.Add(r);
        var bottom = new StackPanel();
        bottom.Children.Add(lblRoute.M(0, 6, 0, 0));
        bottom.Children.Add(bar.M(0, 6, 0, 0));
        AddTab("Routing", Pad(Dock3(top.M(0, 0, 0, 6), bottom, body)), nbAdv);
    }

    string PoolLabel(int p, Dictionary<int, FilterRecord>? rows = null)
    {
        var name = Bank.PoolName(p);
        if (p >= 12 && p < 52)
        {
            rows ??= Bank.DecodeFilters(Blocks, Fs).ToDictionary(f => f.N);
            return $"{name} · {new FRow(rows[p - 12], false).Short}";
        }
        if (p < 12) return $"{name} ({Bank.PoolName(Bank.Routing(Blocks)!.Value.Map1[p])})";
        return name;
    }

    void RefreshRouting()
    {
        if (tvRout == null) return;
        lblRoute.Text = "";
        if (!HaveBank) { tvRout.Fill([]); tvRrec.Fill([]); return; }
        var rows = Bank.DecodeFilters(Blocks, Fs).ToDictionary(f => f.N);
        var bse = HaveBaseBank ? Bank.Routing(Baseline) : null;
        var (map1, map2, slots) = Bank.Routing(Blocks)!.Value;
        var labels = Labels(original: true).ToDictionary(x => x.Output);
        var ro = new List<Row>();
        foreach (var o in Bank.SignalGraph(Blocks))
        {
            int k = o.Output;
            var chain = new[] { Names.Display(o.Source.Text) }.Concat(o.Chain.Select(n => $"bq{n}"));
            bool mod = bse != null && bse.Value.Map2[k] != map2[k];
            bool dead = o.Source.IsNull || o.Source.Kind == SourceKind.Loop;
            var spk = labels.TryGetValue(k, out var lb) ? SpeakerOrRole(lb) : "";
            ro.Add(Table.R(k.ToString(), [k.ToString(), spk.Length > 0 ? spk : "–", Bank.PoolName(map2[k]), string.Join(" → ", chain)], mod, dead));
        }
        tvRout.Fill(ro);
        var rep = Bank.RoutingReport(Blocks)!;
        var outs = Bank.RecordOutputs(Blocks);
        var rr = new List<Row>();
        for (int n = 0; n < Bank.NRec; n++)
        {
            var note = new List<string>();
            if (rep.Cycles.Any(c => c.Contains(n))) note.Add("loop");
            if (rep.Lag.Contains(n)) note.Add("1 sample lag");
            if (rep.Free.Contains(n)) note.Add("free");
            bool mod = bse != null && bse.Value.Slots[n] != slots[n];
            rr.Add(Table.R(n.ToString(), [$"bq{n}", Bank.PoolName(slots[n]), new FRow(rows[n], false).Short,
                                          outs[n].Count > 0 ? string.Join(',', outs[n]) : "–", string.Join(", ", note)], mod, outs[n].Count == 0));
        }
        tvRrec.Fill(rr);
        var txt = rep.Cycles.Count == 0 ? "No loops." : "LOOP: " + string.Join("; ", rep.Cycles.Select(c => string.Join(" → ", c.Select(n => $"bq{n}"))));
        txt += $"  Free records: {(rep.Free.Count > 0 ? string.Join(", ", rep.Free.Select(n => $"bq{n}")) : "none")}." +
               $"  Silent outputs: {(rep.Silent.Count > 0 ? string.Join(", ", rep.Silent) : "none")}.";
        if (bse != null && !(bse.Value.Map1.AsSpan().SequenceEqual(map1) && bse.Value.Map2.AsSpan().SequenceEqual(map2) && bse.Value.Slots.AsSpan().SequenceEqual(slots)))
            txt += "  Routing changed (yellow).";
        lblRoute.Text = txt;
        lblRoute.Foreground = rep.Cycles.Count > 0 ? Err : Fg;
    }

    int? ChoosePool(string title, int current, IEnumerable<int>? exclude = null)
    {
        var rows = Bank.DecodeFilters(Blocks, Fs).ToDictionary(f => f.N);
        var ex = (exclude ?? []).ToHashSet();
        var pools = Enumerable.Range(0, 256).Where(Bank.IsValidPool).Where(p => !ex.Contains(p)).ToList();
        var i = Dialogs.Choose(this, title, pools.Select(p => PoolLabel(p, rows)).ToList(), pools.IndexOf(current));
        return i is int j ? pools[j] : null;
    }

    int? RouteSel(Table tv, string what)
    {
        if (!NeedData()) return null;
        if (tv.SelectedInt is not int v) { Dialogs.Info(this, "Note", $"Select {what} first."); return null; }
        return v;
    }

    void RouteApply(Action fn, string msg)
    {
        try { fn(); }
        catch (ArgumentException e) { Dialogs.Error(this, "Routing", e.Message); return; }
        Log(msg);
        RefreshViews();
    }

    void RouteEditSource()
    {
        if (RouteSel(tvRrec, "a record") is not int n) return;
        int cur = Bank.Routing(Blocks)!.Value.Slots[n];
        if (ChoosePool($"Source for bq{n}", cur, [12 + n]) is int p && p != cur)
            RouteApply(() => Bank.SetRecordSource(Blocks, n, p), $"bq{n} now reads {Bank.PoolName(p)}.");
    }

    void RouteEditOutput()
    {
        if (RouteSel(tvRout, "an output") is not int k) return;
        int cur = Bank.Routing(Blocks)!.Value.Map2[k];
        if (ChoosePool($"Chain end for {OutName(k)}", cur) is int p && p != cur)
            RouteApply(() => Bank.SetOutputSource(Blocks, k, p), $"Output {k} now plays {Bank.PoolName(p)}.");
    }

    void RouteUnhook()
    {
        if (RouteSel(tvRrec, "a record") is not int n) return;
        RouteApply(() =>
        {
            var (recs, outs) = Bank.UnhookRecord(Blocks, n);
            var what = recs.Select(m => $"bq{m}").Concat(outs.Select(k => $"output {k}")).ToList();
            Log($"bq{n} unhooked; rewired: " + (what.Count > 0 ? string.Join(", ", what) : "nothing"));
        }, $"bq{n} is free.");
    }

    void RouteAppend()
    {
        if (RouteSel(tvRrec, "a record") is not int n) return;
        var (rr, ro) = Bank.RecordReaders(Blocks, n);
        if ((rr.Count > 0 || ro.Count > 0) &&
            !Dialogs.Ask(this, "Routing", $"bq{n} is already read. Append it to another output anyway? Its source changes."))
            return;
        var outs = Bank.SignalGraph(Blocks).Select(o => o.Output).ToList();
        var labels = Labels(original: true).ToDictionary(x => x.Output);
        var names = outs.Select(k => OutputName(k, labels.GetValueOrDefault(k))).ToList();
        if (Dialogs.Choose(this, $"Append bq{n} to output", names) is int i)
        {
            int k = outs[i];
            RouteApply(() => Bank.AppendRecord(Blocks, k, n), $"bq{n} appended to the end of output {k}.");
        }
    }

    void RouteBypass()
    {
        if (RouteSel(tvRrec, "a record") is not int n) return;
        RouteApply(() => Bank.BypassRecord(Blocks, n), $"bq{n} set to bypass (b0 = 1, routing unchanged).");
    }

    void RouteReset()
    {
        if (!NeedData() || !HaveBaseBank) return;
        var (_, map2, slots) = Bank.Routing(Baseline)!.Value;
        for (int k = 0; k < map2.Length; k++) Bank.SetOutputSource(Blocks, k, map2[k]);
        for (int n = 0; n < slots.Length; n++) Bank.Poke(Blocks, Bank.RecordSourceOffset(n), [slots[n]]);
        Log("Routing reverted to the loaded state (coefficients kept).");
        RefreshViews();
    }

    // --------------------------------------------------------------- blocks --
    void BuildBlocks()
    {
        tvBlocks = new Table([("adr", "Block / address", 130), ("len", "Length", 60), ("hex", "Content", 900)]);
        tvBlocks.View.FontFamily = Mono;
        tvBlocks.View.MouseDoubleClick += (_, _) => EditBlock();
        AddTab("Blocks", Pad(tvBlocks.View), nbAdv);
    }

    void EditBlock()
    {
        if (tvBlocks.SelectedInt is not int n) return;
        int len = Blocks[n].Length;
        var txt = Dialogs.Input(this, $"Block {n:X2}", $"{len} bytes, hex, space-separated", Hex.Upper(Blocks[n]), mono: true, width: 720);
        if (txt == null) return;
        byte[] nw;
        try { nw = txt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(x => Convert.ToByte(x, 16)).ToArray(); }
        catch (Exception e) when (e is FormatException or OverflowException) { Dialogs.Error(this, "Error", "Invalid hex values"); return; }
        if (nw.Length != len) { Dialogs.Error(this, "Error", $"{nw.Length} bytes instead of {len}"); return; }
        var trial = Blocks.Clone();
        trial.Set(n, nw);
        if (Bank.RoutingChanged(trial, Blocks) &&
            !Dialogs.Ask(this, "Routing", "This edit touches the header or source bytes and rewires filters or outputs.\n\nApply anyway?"))
            return;
        Blocks.Set(n, nw);
        Log($"Block {n:X2} changed.");
        RefreshViews();
    }

    // ------------------------------------------------------------- firmware --
    internal const string InCarFlashText = "Connection 'In-Car': DS2 over the K-Line, gatewayed by the instrument cluster.\n\n" +
        "Reading takes about 98 s per page, so the backup and the read-back take about 13 min each, about 34 min in total. " +
        "Erase and program through the cluster passed on 04.12. and 05.12.2026.\n\nIgnition on (engine off), battery " +
        "charger connected, no other diagnosis, laptop on mains power, do not unplug the cable. An abort after the " +
        "erase leaves the amplifier in the boot loader (recovery, also In-Car, or BDM on the bench).\n\nContinue In-Car?";

    internal static string BuildModText(ModPatch patch) =>
        $"{patch.Summary}\n\nPatch: {patch.LiteralBytes} bytes of mod code, {patch.CopiedBytes} bytes copied from your own image.\n\n" +
        "Build the mod image now? Nothing is sent to the device.";

    void DoFwBuildMod()
    {
        const string title = "Build mod firmware";
        var dlg = new OpenFileDialog
        {
            Title = "Unmodified flash read of the amplifier (2 MB, BDM layout)", Filter = "Image (*.bin)|*.bin|All files|*.*",
            InitialDirectory = SaveDir(),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var raw = File.ReadAllBytes(dlg.FileName);
            var fits = ModPatch.ForBase(raw);
            if (fits.Count == 0)
            {
                var prof = raw.Length == FlashImage.FileSize ? Firmware.ImageProfile(raw).Name : $"{raw.Length} bytes, not a 2 MB image";
                Dialogs.Error(this, title, $"No built-in mod fits this image.\n\nDetected: {prof}\nSHA-256: {FlashImage.Sha256(raw)[..16]}...\n\n" +
                              "Supported bases (unmodified, exact SHA-256):\n" +
                              string.Join("\n", ModPatch.BuiltIn.Select(p => $"  {p.BaseName}  ({p.BaseSha256[..16]}...)").Distinct()));
                return;
            }
            var patch = fits[0];
            if (!Dialogs.Ask(this, title, BuildModText(patch)))
                return;
            var img = patch.Apply(raw);
            var save = new SaveFileDialog
            {
                Title = "Save mod image", InitialDirectory = Path.GetDirectoryName(dlg.FileName),
                FileName = Path.GetFileNameWithoutExtension(dlg.FileName) + $"_Mod{patch.Version}_{patch.ResultCrc}.bin",
                Filter = "Image (*.bin)|*.bin",
            };
            if (save.ShowDialog(this) != true) return;
            File.WriteAllBytes(save.FileName, img);
            Log($"{title}: {patch.Id} -> {save.FileName} (SHA-256 {patch.ResultSha256[..16]}..., CRC {patch.ResultCrc})");
            Dialogs.Info(this, title, $"Saved {Path.GetFileName(save.FileName)}\n\nCRC {patch.ResultCrc}, SHA-256 verified.\n\n" +
                                      "Program it with 'Write firmware …'. Keep the original read: it is your way back.");
        }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidDataException or UnauthorizedAccessException)
        {
            Dialogs.Error(this, title, e.Message);
        }
    }

    void BuildFirmware()
    {
        Button B2(string text, Action cmd, string hint) { var b = Btn(text, cmd, tip: hint); busyControls.Add(b); return b; }
        var row = Row(B2("Read ident", DoFwIdent, "00 ident and firmware detection; compares SW/DI/CI with flash 3E:4005-4007 (06 read)."),
                      B2("SW ident / protection", DoFwInfo, "1B 11 software ident and 1B 13 protection values (converter channels 2/3)."),
                      B2("Read fault memory", DoFwFaults, "04 01: fault codes from internal EEPROM $3200. Read-only."),
                      B2("Runtime values / level", DoFwValues, "1B 01 runtime values 0..8 and 1B 14 level calculation (3 sets)."),
                      B2("Read flash …", DoFwRead, "06 reads of pages 38-3F (4096 requests, about 18 min) into a 2 MB BDM-layout image. Read-only."));
        var row2 = Row(B2("Build mod firmware …", DoFwBuildMod, "Applies a built-in mod patch (two-stage delay 0.3) to your own unmodified " +
                                                                  "flash read and saves the mod image. Offline, no device access."),
                       B2("Write firmware …", () => DoFwFlash(false), "Backup flash and coding, RAM kernels (07 F0, read-back), erase 1C 31, " +
                                                                       "program 07 FF, close 1C 32, full read-back compare. Bench or In-Car connection."),
                       B2("Recovery from loader …", () => DoFwFlash(true), "For a device left in the boot loader after an aborted flash. " +
                                                                            "No ident and no backup possible. Not tested on hardware."));
        fwKeepLoader = new CheckBox { Content = "Keep device loader (crossflash)", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        fwKeepLoader.Tip("Program the image with the boot loader of the device instead of the image's own (e.g. 9.125.751 hardware with the " +
                         "9.138.102 firmware). Without it an image with a different loader is refused. Part number unchanged.");
        row2.Children.Add(fwKeepLoader);
        TextBlock Mono1() { var t = Text(""); t.FontFamily = Mono; t.Margin = new Thickness(0, 4, 0, 4); return t; }
        lblFlash = Text("", wrap: true);
        lblFw = Text("", wrap: true);
        lblFwInfo = Mono1();
        lblFaults = Mono1();
        lblValues = Mono1();
        var sp = new StackPanel();
        sp.Children.Add(Row(Text("Serial line"), Text("Baud").M(12, 0, 4), baud.Tip("Line rate. DSP2 diagnostics: 9600."),
                            Text("Parity").M(12, 0, 4), parity.Tip("DS2: E (even).")).M(0, 0, 0, 10));
        foreach (var e in new UIElement[]
                 {
                     row, row2.M(0, 6, 0, 0), lblFlash.M(0, 6, 0, 0), lblFw.M(0, 8, 0, 4), lblFwInfo, lblFaults, lblValues,
                     Note("Read-only: 1B 11 / 1B 13 / 04 / 1B 01 / 1B 14. Protection values are raw converter readings (channels 2 and 3, thresholds " +
                          "from blocks 42/43, cut-off fixed at $C3); temperature is an interpretation. Fault memory: internal EEPROM $3200, status bit 5 = " +
                          "present, bits 0-4 = count; clearing (05) is not offered.\nLevel: contribution per tone control at 7 points and the sum (unit " +
                          "probably dB × 10 resp. dB). Negative answer A2: diagnostic session missing.").M(0, 0, 0, 4),
                     Note("Ident 00: part number, HW, BI and date from block B9; SW, DI and CI fixed in flash 3E:4005-4007 (firmware report section 8). " +
                          "A mod keeps them, so the firmware is identified by the stored flash CRC 3F:DFFC and the mod info block 3A:8000.\nNCS checks only " +
                          "the coding index (C02: CI 02). Read flash via 06, read-only, pages 38-3F, 4096 requests; byte-identical to the BDM dump on the " +
                          "bench unit.").M(0, 8),
                     Note("Write firmware (Bench or In-Car): backs up flash and coding, loads and verifies the RAM kernels, erases " +
                          "via the boot loader (1C 31), programs 07 FF, closes with 1C 32 and compares the read-back flash byte by byte. About 25 min, 5 min " +
                          "of it erase and program (In-Car: the reads take about 13 min each, about 34 min in total). EEPROMs untouched. Passed on the bench " +
                          "(02.12. and 04.12.2026) and through the instrument cluster (In-Car, 04.12. and 05.12.2026); recovery not tested, BDM remains " +
                          "the return path.\nBuild mod firmware: needs an unmodified flash read (Read flash …) of 9.138.102 CI03 or 9.125.751 CI02. " +
                          "The patch contains only the mod code; the result is checked by SHA-256 and flash CRC.\n" +
                          $"Log: {S.FlashLogDir.Replace(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%")}").M(0, 0, 0, 4),
                 })
            sp.Children.Add(e);
        AddTab("Firmware", Pad(new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }), nbAdv);
    }

    void DoFwIdent() => RunBg(() =>
    {
        var (link, info) = ConnectIdent();
        using (link)
        {
            Post(() => { Info = info; ShowDevice(); });
            var m = Device.ReadMem(link, Device.IdentFlash, 3);
            bool same = m[0].ToString("X2") == info.Str("sw") && m[1].ToString("X2") == info.Str("di") && m[2].ToString("X2") == info.Str("ci");
            LogBg($"Flash 3E:4005-4007: SW {m[0]:X2}, DI {m[1]:X2}, CI {m[2]:X2} - " +
                  (same ? "matches the ident" : "differs from the ident: other version, check addresses"));
            DeviceProfile(link, info);
        }
    });

    void DoFwInfo() => RunBg(() =>
    {
        SwIdent sw;
        Protection prot;
        using (var link = OpenLink())
        {
            sw = Device.DecodeSwIdent(Device.ReadInfo(link, Device.InfoSw));
            prot = Device.DecodeProtection(Device.ReadInfo(link, Device.InfoProtect));
        }
        Post(() => ShowFwInfo(sw, prot));
    });

    void DoFwFaults() => RunBg(() =>
    {
        List<Fault> faults;
        using (var link = OpenLink()) faults = Device.ReadFaults(link);
        Post(() => ShowFaults(faults));
    });

    void ShowFaults(List<Fault> faults, string source = "device, command 04", bool live = true)
    {
        if (lblFaults == null) return;
        var lines = new List<string> { $"Fault memory ({source}): {faults.Count} entr{(faults.Count == 1 ? "y" : "ies")}" };
        lines.AddRange(faults.Select(f => $"  Code {f.Code:X2}  {(f.Active ? "present" : "stored")}, {f.Count}x  {f.Text}"));
        lines.Add(Device.FaultCrcHint(faults));
        lblFaults.Text = string.Join("\n", lines);
        lblFaults.Foreground = faults.Any(f => f.Active) ? Err : Fg;
        if (live)
        {
            Log(lblFaults.Text);
            ShowTab("Advanced", "Firmware");
        }
    }

    void DoFwValues() => RunBg(() =>
    {
        List<int> values;
        LevelReport level;
        using (var link = OpenLink())
        {
            values = Enumerable.Range(0, Device.ValueNames.Length).Select(k => Device.ReadValue(link, k)).ToList();
            level = Device.DecodeLevel(Device.ReadLevel(link));
        }
        Post(() => ShowValues(values, level));
    });

    void ShowValues(List<int> values, LevelReport level)
    {
        var lines = new List<string> { "Runtime values (1B 01, low byte):" };
        lines.AddRange(values.Select((v, k) => $"  {k}: {v,3}  {Device.ValueNames[k]}"));
        lblValues.Text = string.Join("\n", lines) + "\n" + Device.LevelText(level);
        Log(lblValues.Text);
        ShowTab("Advanced", "Firmware");
    }

    void ShowFwInfo(SwIdent sw, Protection p)
    {
        lblFwInfo.Text = $"Software ident (1B 11): {sw.Raw}\n" +
                         $"  3E:4000 {sw.B4000:X2}  3E:4003 {sw.B4003:X2}  3E:4004 {sw.B4004:X2}  DSP id {sw.DspId}  3E:4001-4002 {sw.B4001_4002}\n" +
                         $"Protection values (1B 13): {p.Raw}\n" +
                         $"  Channel 2: {Hx2(p.Ch2)}  step 1 from {Hx2(p.Step1)}, step 2 from {Hx2(p.Step2)}, cut-off from {Hx2(p.Cutoff)}, release below {Hx2(p.End2)}\n" +
                         $"  Channel 3: {Hx2(p.Ch3)}  threshold {Hx2(p.Lim3)}, release below {Hx2(p.End3)}\n" +
                         $"  State: {p.State}";
        Log(lblFwInfo.Text);
        ShowTab("Advanced", "Firmware");
    }

    void DoFwRead()
    {
        var folder = SaveDir();
        var suggested = CodingFiles.SuggestName(Info, "Flash", folder, [".bin", ".json"]) + ".bin";
        var dlg = new SaveFileDialog { Title = "Save flash image", InitialDirectory = folder, FileName = suggested, Filter = "Image (*.bin)|*.bin" };
        if (dlg.ShowDialog(this) != true) return;
        var outPath = dlg.FileName;
        _saveDir = Path.GetDirectoryName(outPath);
        RunBg(() =>
        {
            JsonObject? info = null;
            byte[] img;
            using (var link = OpenLink())
            {
                try
                {
                    info = Device.Identify(link);
                    var i2 = info;
                    Post(() => { Info = i2; ShowDevice(); });
                }
                catch (Exception e) { LogBg($"Ident failed: {e.Message}"); }
                img = FlashImage.Read(link, log: LogBg, progress: ProgressBg);
            }
            var target = outPath;
            // suggested name kept but another device attached: name from the fresh ident
            if (Path.GetFileName(outPath) == suggested && info != null)
            {
                var dir = Path.GetDirectoryName(outPath)!;
                target = Path.Combine(dir, CodingFiles.SuggestName(info, "Flash", dir, [".bin", ".json"]) + ".bin");
            }
            var side = FlashImage.Save(target, img, FlashImage.Pages, info, $"diagnostic command 06 via {_conn.Port}");
            LogBg($"Written: {target} + {side}");
            Post(() => FwResult(img, Path.GetFileName(target)));
        });
    }

    void FwResult(byte[] img, string label)
    {
        if (img.Length < 0x100000) { Dialogs.Error(this, "Firmware", "Image too small; expected the 2 MB BDM-dump layout."); return; }
        var (sw, di, ci) = FlashImage.Ident(img);
        int stored = FlashImage.StoredCrc(img), calc = FlashImage.Crc(img);
        lblFw.Text = $"{label}: SW {sw:X2}, DI {di:X2}, CI {ci:X2};  flash CRC stored {stored:X4}, calculated {calc:X4} " +
                     $"({(stored == calc ? "OK" : "MISMATCH")})\nFirmware: " + Firmware.ImageProfile(img, Info).Summary();
        Log(lblFw.Text);
        ShowTab("Advanced", "Firmware");
    }

    void DoFwFlash(bool recovery)
    {
        var title = recovery ? "Recovery" : "Write firmware";
        if (Busy) return;
        if (string.IsNullOrWhiteSpace(port.Text))
        {
            Dialogs.Error(this, title, "Select a COM port first.");
            return;
        }
        int kind = transport.SelectedIndex == 1 ? 1 : 0;
        if (kind == 0 && !Dialogs.Ask(this, title, InCarFlashText, warn: true))
            return;
        var orig = S.OriginalImagePath;
        var dlg = new OpenFileDialog
        {
            Title = "Target image (2 MB, BDM layout)", Filter = "Image (*.bin)|*.bin|All files|*.*",
            InitialDirectory = Directory.Exists(Path.GetDirectoryName(orig)) ? Path.GetDirectoryName(orig) : SaveDir(),
            FileName = File.Exists(orig) ? Path.GetFileName(orig) : "",
        };
        if (dlg.ShowDialog(this) != true) return;
        var path = dlg.FileName;
        FlashTarget target;
        KernelSet kernels;
        try
        {
            var raw = File.ReadAllBytes(path);
            bool other = !ModPatch.KnownSha256.Contains(FlashImage.Sha256(raw));
            if (other && !Dialogs.Ask(this, title, "This image is NOT a known image (supported BMW original or a mod built by " +
                                      $"DSP2-Studio).\n\nDetected: {Firmware.ImageProfile(raw).Name}\n\n" +
                                      "Continue only with a verified image. Use it?", warn: true))
                return;
            target = Flasher.LoadTarget(path, allowOther: other);
            kernels = Flasher.LoadKernels(S.KernelDir);
        }
        catch (Exception e) when (e is IOException or ArgumentException or FlashException or UnauthorizedAccessException or KeyNotFoundException)
        {
            Dialogs.Error(this, title, e.Message);
            return;
        }
        string? expect = null;
        if (recovery)
        {
            // no ident possible in the loader: the part number must be named
            expect = Dialogs.Input(this, title, "Expected part number of the device (no ident possible in the loader):", Info.Str("sachnummer") ?? "");
            if (string.IsNullOrWhiteSpace(expect)) return;
            expect = expect.Trim();
        }
        var steps = recovery
            ? "Recovery: the device must be in the loader (after an abort and ignition off/on). No ident and no backup possible."
            : "Sequence: check ident, back up flash (about 18 min) and coding, load and verify kernels; you are asked once more before " +
              "erasing. Then erase and program (about 6 min), restart, full read-back (about 18 min).";
        bool keepLoader = fwKeepLoader.IsChecked == true;
        if (keepLoader) steps += "\n\nCrossflash: the device keeps its own boot loader; the part number stays unchanged.";
        if (!Dialogs.Ask(this, title, $"Target: {Path.GetFileName(path)}\nCRC {target.Crc:X4}, port {port.Text} ({(kind == 1 ? "Bench" : "In-Car")})\n\n{steps}\n\n" +
                                      "Keep the supply on, do not close the Studio. Have the BDM return path ready.\n\nStart?", warn: true))
            return;
        lblFlash.Text = $"{title} running …";
        lblFlash.Foreground = Warn;
        var logDir = S.FlashLogDir;
        RunBg(() =>
        {
            Flasher? flasher = null;
            bool ok;
            using (var link = OpenLink(kind))
            {
                try
                {
                    flasher = new Flasher(link, target, kernels, logDir, recovery: recovery, expectIdent: expect, keepLoader: keepLoader,
                                          confirm: AskFromWorker, log: LogBg, progress: ProgressBg);
                    Flashing = true;
                    ok = flasher.Run();
                }
                catch (FlashException e)
                {
                    Post(() => FlashFinished(false, $"{e.Message}\nState: {e.State}"));
                    throw new InvalidOperationException($"{e.Message}\n\nState: {e.State}\n\nLog: {flasher?.LogFile ?? "-"}");
                }
                finally { Flashing = false; }
            }
            var pr = flasher.Protocol;
            var info = pr["ident_nachher"] as JsonObject;
            if (info is { Count: > 0 }) { var i2 = (JsonObject)info.DeepClone(); Post(() => { Info = i2; ShowDevice(); }); }
            var last = (pr["schritte"] as JsonArray)?.LastOrDefault() as JsonObject;
            var text = $"{pr["bezeichnung"]}: {(ok ? "PASSED" : "FAILED")} - CRC {pr["crc_berechnet"]}/{pr["crc_gespeichert"]}, " +
                       $"{pr["abweichende_bytes"]} differing bytes ({last?["datei"]})";
            Post(() => FlashFinished(ok, text));
            if (ok && info is { Count: > 0 })
            {
                try
                {
                    using var link = OpenLink(kind);
                    DeviceProfile(link, (JsonObject)info.DeepClone());
                }
                catch (Exception e) { LogBg($"Firmware detection after flash failed: {e.Message}"); }
            }
        });
    }

    /// <summary>Confirmation from the flash worker, asked on the UI thread.</summary>
    bool AskFromWorker(string text)
        => Dispatcher.Invoke(() => Dialogs.Ask(this, "Erase and program", text + "\n\nErase and program now?", warn: true));

    void FlashFinished(bool ok, string text)
    {
        lblFlash.Text = text;
        lblFlash.Foreground = ok ? Ok : Err;
        // firmware changed: drop cached device data and the old profile
        Backup.Clear();
        Profile = null;
        ApplyProfile();
        ShowTab("Advanced", "Firmware");
        if (ok) Dialogs.Info(this, "Write firmware", text);
        else if (text.Contains("differing bytes")) Dialogs.Error(this, "Write firmware", text);
    }

    // ------------------------------------------------------------------ log --
    void BuildLog() => AddTab("Log", Pad(logBox), nbAdv);
}
