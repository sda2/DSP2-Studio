using System.Numerics;
using System.Text.Json.Nodes;
using Dsp2.Core;

namespace Dsp2.Tests;

/// <summary>Every dataset through decoders and edits, compared with the Python reference.</summary>
public class DatasetTests
{
    static readonly double[] Freqs = [20.0, 31.5, 50.0, 80.0, 125.0, 200.0, 315.0, 500.0, 800.0, 1250.0, 2000.0, 3150.0,
                                      5000.0, 8000.0, 12500.0, 20000.0];

    static CodingData LoadDataset(JsonObject r) => CodingFiles.Load(Path.Combine(Ref.Root, Ref.S(r["file"])!));

    static JsonObject Diff(CodingData before, CodingData after)
    {
        var o = new JsonObject();
        foreach (int n in before.Numbers.Union(after.Numbers).Order())
            if (!before.SameBlock(after, n)) o[n.ToString("X2")] = after.Get(n) is { } d ? Hex.Of(d) : null;
        return o;
    }

    static JsonArray Steps(IEnumerable<LiveStep> steps)
        => new(steps.Select(s => (JsonNode)new JsonArray(s.Text, Hex.Of(s.Frame))).ToArray());

    /// <summary>Runs an edit on a copy (with baseline copy) and compares result and changed blocks.</summary>
    static void Edit(Ref t, string name, JsonObject exp, CodingData cd, Func<CodingData, CodingData, object?> fn)
    {
        var e = exp[name] as JsonObject;
        if (e == null) { t.Fail(name, "missing in reference"); return; }
        var work = cd.Clone();
        var bas = cd.Clone();
        object? res;
        try { res = fn(work, bas); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            if (e["error"] is null) t.Fail(name, $"C# error '{ex.Message}', Python ok {e["ok"]?.ToJsonString()}");
            else if (Ref.S(e["error"]) != ex.Message) t.Fail(name, $"error text\n    py: {e["error"]}\n    cs: {ex.Message}");
            return;
        }
        if (e["error"] is not null) { t.Fail(name, $"Python error '{e["error"]}', C# ok"); return; }
        t.Eq(name + ".ok", e["ok"], res);
        var d = Diff(cd, work);
        if (!JsonNode.DeepEquals(e["diff"], d))
        {
            var ed = e["diff"]!.AsObject();
            var keys = ed.Select(kv => kv.Key).Union(d.Select(kv => kv.Key)).Order();
            foreach (var k in keys)
                if (!JsonNode.DeepEquals(ed[k], d[k])) t.Fail(name + ".diff." + k, $"\n    py: {ed[k]?.ToString() ?? "-"}\n    cs: {d[k]?.ToString() ?? "-"}");
        }
    }

    static object?[] RecordRow(FilterRecord f) =>
    [
        f.N, f.Offset, f.Tag is { } tg ? new object[] { tg.Tag1, tg.Src } : null, f.Coeff.ToArray(), f.Src, f.Outputs,
        f.Eeprom, f.Type.PyName(), f.Analysis.F0, f.Analysis.Q, f.Analysis.Gain,
        f.Type == FilterType.Empty ? null : f.Analysis.Dc, f.Type == FilterType.Empty ? null : f.Analysis.Ny,
        f.Analysis.Stable, f.Role,
    ];

    static readonly string[] RecordKeys = ["n", "off", "tag", "coeff", "src", "outputs", "eeprom", "typ", "f0", "Q", "gain", "dc", "ny", "stable", "rolle"];

    static void Records(Ref t, string path, JsonNode? exp, List<FilterRecord> act)
    {
        var a = exp!.AsArray();
        if (a.Count != act.Count) { t.Fail(path, $"count {a.Count} vs {act.Count}"); return; }
        for (int i = 0; i < act.Count; i++)
        {
            var row = RecordRow(act[i]);
            for (int k = 0; k < RecordKeys.Length; k++)
                t.Eq($"{path}[{i}].{RecordKeys[k]}", a[i]![RecordKeys[k]], row[k]);
        }
    }

    [ResearchTheory]
    [MemberData(nameof(Ref.Datasets), MemberType = typeof(Ref))]
    public void Decoders(string file)
    {
        var r = Ref.Load(file);
        var t = new Ref();
        var cd = LoadDataset(r);
        // blocks and info as loaded
        foreach (var (k, v) in r["blocks"]!.AsObject())
            t.Eq("blocks." + k, v, Hex.Of(cd[Convert.ToInt32(k, 16)]));
        t.Eq("info", r["info"], (JsonNode?)cd.Info ?? null);
        var crc = Bank.CheckCrc(cd);
        t.Eq("crc", r["crc"], crc is var (c, s) ? new object[] { c, s } : null);
        t.Eq("variant", r["variant"], Bank.DetectVariant(cd));
        t.Eq("vehicle", r["vehicle"], Mapping.VehicleFromCoding(cd));
        t.Eq("offline_profile", r["offline_profile"], Firmware.OfflineProfile(cd).Id);
        var ds = DelayMod.State(cd);
        t.Eq("delay_state.marked", r["delay_state"]!["marked"], ds.Marked);
        t.Eq("delay_state.complete", r["delay_state"]!["complete"], ds.Complete);
        t.Eq("delay_state.groups", r["delay_state"]!["groups"], ds.Groups);
        t.Eq("delay_state.fine", r["delay_state"]!["fine"], ds.Fine);
        var faults = Device.FaultsFromBlocks(cd);
        if (faults == null) t.Eq("faults", r["faults_blocks"], null);
        else
        {
            var fa = r["faults_blocks"]!.AsArray();
            t.Eq("faults.count", fa.Count, faults.Count);
            for (int i = 0; i < Math.Min(fa.Count, faults.Count); i++)
            {
                t.Eq($"faults[{i}].code", fa[i]!["code"], faults[i].Code);
                t.Eq($"faults[{i}].status", fa[i]!["status"], faults[i].Status);
                t.Eq($"faults[{i}].text", fa[i]!["text"], faults[i].Text);
            }
        }
        var cv = Coding.Values(cd);
        var ecv = r["coding_values"]!.AsArray();
        t.Eq("coding_values.count", ecv.Count, cv.Count);
        for (int i = 0; i < Math.Min(ecv.Count, cv.Count); i++)
        {
            var e = ecv[i]!;
            t.Eq($"cv[{i}].name", e["name"], cv[i].Name);
            t.Eq($"cv[{i}].raw", e["raw"], cv[i].Raw);
            t.Eq($"cv[{i}].value", e["value"], cv[i].Value);
            t.Eq($"cv[{i}].label", e["label"], cv[i].Label);
            t.Eq($"cv[{i}].human", e["human"], cv[i].Human);
            var opts = e["options"]!.AsObject().Select(kv => kv.Key + "=" + kv.Value).ToList();
            t.Eq($"cv[{i}].options", new JsonArray(opts.Select(x => (JsonNode)x).ToArray()), cv[i].Options.Select(o => o.Variant + "=" + o.Hex).ToList());
        }
        var lp = Coding.Loudness(cd);
        if (lp == null) t.Eq("loudness", r["loudness"], null);
        else
        {
            t.Eq("loudness.threshold", r["loudness"]!["threshold"], lp.Threshold);
            t.Eq("loudness.corner", r["loudness"]!["corner"], lp.Corner);
        }
        t.Eq("loudness_boost", r["loudness_boost"], Enumerable.Range(0, 14).Select(i => Coding.LoudnessBoost(lp, i * 3)).ToList());
        var t1 = Target1.Params(cd);
        if (t1 == null) t.Eq("target1", r["target1"], null);
        else
        {
            var e = r["target1"]!;
            t.Eq("t1.lines", e["lines"]!.AsArray().Select(x => x!["samples"]).ToJsonArray(), t1.Lines.Select(x => x.Samples).ToList());
            t.Eq("t1.diff", e["diffusors"]!.AsArray().Select(x => x!["value"]).ToJsonArray(), t1.Diffusors.Select(x => x.Value).ToList());
            for (int i = 0; i < t1.Presets.Count; i++)
            {
                t.Eq($"t1.presets[{i}].mix", e["presets"]![i]!["mix"], t1.Presets[i].Mix);
                t.Eq($"t1.presets[{i}].damp1", e["presets"]![i]!["damp1"], t1.Presets[i].Damp1);
                t.Eq($"t1.presets[{i}].line0", e["presets"]![i]!["line0"], t1.Presets[i].Line0);
            }
            for (int i = 0; i < t1.Steps.Count; i++)
                t.Eq($"t1.steps[{i}]", new JsonArray(e["steps"]![i]!["wet_front"]?.DeepClone(), e["steps"]![i]!["wet_rear"]?.DeepClone(),
                                                     e["steps"]![i]!["dry_front"]?.DeepClone(), e["steps"]![i]!["dry_rear"]?.DeepClone(),
                                                     e["steps"]![i]!["effect"]?.DeepClone()),
                     new[] { t1.Steps[i].WetFront, t1.Steps[i].WetRear, t1.Steps[i].DryFront, t1.Steps[i].DryRear, t1.Steps[i].Effect });
            t.Eq("t1.rest", e["rest"], t1.Rest);
        }
        var rd = Timing.RearDelay(cd);
        if (rd == null) t.Eq("rear_delay", r["rear_delay"], null);
        else
        {
            var e = r["rear_delay"]!;
            t.Eq("rd", new JsonArray(e["value"]?.DeepClone(), e["samples"]?.DeepClone(), e["ms"]?.DeepClone(), e["m"]?.DeepClone(),
                                     e["clamped"]?.DeepClone(), e["sum_front"]?.DeepClone(), e["outputs"]?.DeepClone()),
                 new object?[] { rd.Value, rd.Samples, rd.Ms, rd.M, rd.Clamped, rd.SumFront, rd.Outputs });
        }
        if (r["filters"] is null) { t.AssertNone(file); return; }

        Records(t, "filters", r["filters"], Bank.DecodeFilters(cd));
        Records(t, "tail", r["tail"], Bank.DecodeTailFilters(cd));
        var bass = Bank.BassPath(cd)!.Value;
        t.Eq("bass.gain", r["bass"]!["gain"], bass.Gain);
        t.Eq("bass.targets", r["bass"]!["targets"], new object[] { bass.Targets.Item1, bass.Targets.Item2 });
        var graph = Bank.SignalGraph(cd);
        for (int k = 0; k < graph.Count; k++)
        {
            var e = r["graph"]![k]!;
            var g = graph[k];
            t.Eq($"graph[{k}]", new JsonArray(e["output"]?.DeepClone(), e["line"]?.DeepClone(), e["slot"]?.DeepClone(), e["source"]?.DeepClone(),
                                              e["chain"]?.DeepClone(), e["lag"]?.DeepClone()),
                 new object[] { g.Output, g.Line, g.Slot, g.Source.Text, g.Chain, g.Lag });
        }
        var rr = Bank.RoutingReport(cd)!;
        t.Eq("rr.cycles", r["routing_report"]!["cycles"], rr.Cycles);
        t.Eq("rr.lag", r["routing_report"]!["lag"], rr.Lag);
        t.Eq("rr.free", r["routing_report"]!["free"], rr.Free);
        t.Eq("rr.silent", r["routing_report"]!["silent"], rr.Silent);
        t.Eq("active", r["active"], Bank.ActiveOutputs(cd));
        var roles = Bank.OutputRoles(cd);
        for (int k = 0; k < roles.Count; k++)
        {
            var e = r["roles"]![k]!;
            t.Eq($"roles[{k}].role", e["role"], roles[k].Role);
            t.Eq($"roles[{k}].source", e["source"], roles[k].Source);
            t.Eq($"roles[{k}].band", e["band"], roles[k].Band is var (lo, hi) ? new object[] { lo, hi } : null);
        }
        var flags = Bank.ChannelFlags(cd);
        for (int k = 0; k < flags.Count; k++)
        {
            var e = r["flags"]![k]!;
            t.Eq($"flags[{k}]", new JsonArray(e["raw"]?.DeepClone(), e["side"]?.DeepClone(), e["zone"]?.DeepClone(), e["group"]?.DeepClone()),
                 new object[] { flags[k].Raw, flags[k].Side, flags[k].Zone, flags[k].Group });
        }
        var dac = Bank.DacLevels(cd);
        for (int k = 0; k < dac.Count; k++)
        {
            var e = r["dac"]![k]!;
            t.Eq($"dac[{k}]", new JsonArray(e["chip"]?.DeepClone(), e["reg"]?.DeepClone(), e["raw"]?.DeepClone(), e["mdb"]?.DeepClone(), e["db"]?.DeepClone()),
                 new object[] { dac[k].Chip, dac[k].Reg, dac[k].Raw, dac[k].Mdb, dac[k].Db });
        }
        var labels = Mapping.CodingLabels(cd);
        for (int k = 0; k < labels.Count; k++)
        {
            t.Eq($"labels[{k}].speaker", r["coding_labels"]![k]!["speaker"], labels[k].Speaker);
            t.Eq($"labels[{k}].display", r["coding_labels"]![k]!["display"], Names.Display(labels[k].Speaker));
        }
        t.Eq("heckdelay_outputs", r["heckdelay_outputs"], Enumerable.Range(0, 12).Select(k => (object?)Timing.OutputHeckdelay(cd, k)).ToList());
        t.Eq("mute_record", r["mute_record"], Enumerable.Range(0, 12).Select(k => (object?)Bank.MuteRecordFor(cd, k)).ToList());
        t.Eq("free", r["free"], Bank.FreeRecords(cd));
        t.Eq("cycles", r["cycles"], Bank.RoutingCycles(cd));
        foreach (var mode in Bank.TestModes)
        {
            var plan = Bank.TestPlan(cd, mode);
            t.Eq($"test_plan.{mode}", r["test_plan"]![mode], plan.Select(p => new object[] { p.Name, p.Active, p.Why }).ToList());
        }
        for (int k = 0; k < 12; k++)
        {
            var e = r["response"]![k.ToString()]!;
            var h = Freqs.Select(f => Bank.OutputResponse(cd, k, f)).ToList();
            t.Eq($"resp[{k}].mag_db", e["mag_db"], h.Select(x => x.Magnitude > 0 ? 20 * Math.Log10(x.Magnitude) : double.NegativeInfinity).ToList(), 1e-9, 1e-9);
            PhaseEq(t, $"resp[{k}].phase", e["phase"], Bank.OutputPhaseDeg(cd, k, Freqs));
            PhaseEq(t, $"resp[{k}].phase_rel0", e["phase_rel0"], Bank.OutputPhaseDeg(cd, k, Freqs, reference: 0));
            t.Eq($"resp[{k}].gd", e["gd_ms"], Bank.OutputGroupDelayMs(cd, k, Freqs), 1e-6, 1e-9);
            t.Eq($"resp[{k}].gd_nohd", e["gd_ms_nohd"], Bank.OutputGroupDelayMs(cd, k, Freqs, rearDelay: false), 1e-6, 1e-9);
            t.Eq($"resp[{k}].chain_db", e["chain_db"], Biquad.ChainResponseDb(Bank.OutputChainCoeffs(cd, k), Freqs), 1e-9, 1e-9);
            t.Eq($"resp[{k}].extra", e["extra"], Bank.OutputExtraSamples(cd, k));
        }
        t.AssertNone(file);
    }

    static void PhaseEq(Ref t, string path, JsonNode? exp, double[] act)
    {
        var a = exp!.AsArray();
        for (int i = 0; i < act.Length; i++)
        {
            var ev = a[i]!.GetValueKind() == System.Text.Json.JsonValueKind.String ? double.NaN : a[i]!.GetValue<double>();
            double d = Math.Abs(ev - act[i]);
            if (double.IsNaN(ev) != double.IsNaN(act[i]) || (!double.IsNaN(ev) && Math.Min(d, Math.Abs(d - 360)) > 1e-7))
                t.Fail($"{path}[{i}]", $"expected {ev:R}, got {act[i]:R}");
        }
    }

    [ResearchTheory]
    [MemberData(nameof(Ref.Datasets), MemberType = typeof(Ref))]
    public void Edits(string file)
    {
        var r = Ref.Load(file);
        if (r["edits"] is not JsonObject e) return;
        var t = new Ref();
        var cd = LoadDataset(r);
        for (int k = 0; k < 12; k++)
        {
            int kk = k;
            Edit(t, $"attenuate_out_{k}", e, cd, (w, b) => Bank.AttenuateOutput(w, kk, -6.0, b));
            Edit(t, $"invert_{k}", e, cd, (w, b) => Bank.InvertOutput(w, kk, b, true));
            Edit(t, $"invert_back_{k}", e, cd, (w, b) => new object?[] { Bank.InvertOutput(w, kk, b, true), Bank.InvertOutput(w, kk, b, false) });
            Edit(t, $"mute_{k}", e, cd, (w, b) => Bank.MuteOutput(w, kk));
            Edit(t, $"hd_on_{k}", e, cd, (w, b) => Timing.SetOutputHeckdelay(w, kk, true));
            Edit(t, $"hd_off_{k}", e, cd, (w, b) => Timing.SetOutputHeckdelay(w, kk, false));
            Edit(t, $"dac_{k}", e, cd, (w, b) => { Bank.SetDacAttenuation(w, kk, 7 + kk); return null; });
        }
        foreach (int n in new[] { 0, 5, 17, 39 })
        {
            Edit(t, $"atten_rec_{n}", e, cd, (w, b) => { Bank.SetFilterAttenuation(w, n, -3.5, b); return null; });
            Edit(t, $"bypass_{n}", e, cd, (w, b) => Bank.BypassRecord(w, n).ToArray());
            Edit(t, $"unhook_{n}", e, cd, (w, b) => Bank.UnhookRecord(w, n));
            t.Eq($"readers_{n}", e[$"readers_{n}"]!["ok"], Bank.RecordReaders(cd, n));
        }
        foreach (var (n, p) in new[] { (3, 52), (10, 22), (20, 33), (30, 58), (1, 99) })
            Edit(t, $"source_{n}_{p}", e, cd, (w, b) => { Bank.SetRecordSource(w, n, p); return null; });
        foreach (var (k, n) in new[] { (0, 39), (5, 38), (11, 37) })
            Edit(t, $"append_{k}_{n}", e, cd, (w, b) => { Bank.AppendRecord(w, k, n); return null; });
        Edit(t, "out_source_4_53", e, cd, (w, b) => { Bank.SetOutputSource(w, 4, 53); return null; });
        foreach (var typ in FilterTypes.DesignTypes)
            Edit(t, $"design_7_{typ.PyName()}", e, cd, (w, b) => Bank.SetFilterCoefficients(w, 7, Biquad.Design(typ, 640.0, 1.3, 4.5)).ToArray());
        Edit(t, "design_tail_42", e, cd, (w, b) => Bank.SetFilterCoefficients(w, 42, Biquad.Design(FilterType.LowShelf, 120.0, 0.8, -3.0)).ToArray());
        foreach (var (ms, key) in new[] { (0.0, "0"), (0.5, "0.5"), (1.0, "1.0"), (2.9, "2.9") })
            Edit(t, $"heckdelay_{key}", e, cd, (w, b) => Timing.SetHeckdelay(w, ms));
        Edit(t, "level_pair_2", e, cd, (w, b) => { Bank.SetLevelPair(w, 2, 1234, null); return null; });
        Edit(t, "loudness", e, cd, (w, b) => { Coding.SetLoudness(w, 10, 3, 4, 150); return null; });
        foreach (var v in Coding.Variants)
            Edit(t, $"reset_{v}", e, cd, (w, b) => Coding.Reset(w, v));
        foreach (var (name, raw) in new[] { ("E85", new byte[] { 0 }), ("HECKDELAY", new byte[] { 0x10 }), ("GAE_TABELLE", new byte[] { 2 }),
                                             ("ECKFREQUENZ_LOUDNESS", new byte[] { 0, 0x96 }) })
            Edit(t, $"coding_{name}", e, cd, (w, b) => { Coding.SetValue(w, name, raw); return null; });
        Edit(t, "fix_crc", e, cd, (w, b) => Bank.FixCrc(w) is var (o, nw) ? new object[] { o, nw } : null);
        foreach (var mode in Bank.TestModes)
        {
            var plan = Bank.TestPlan(cd, mode).Take(3).ToList();
            var arr = e[$"testbank_{mode}"]!.AsArray();
            for (int i = 0; i < plan.Count; i++)
            {
                var tmp = new JsonObject { ["x"] = arr[i]!.DeepClone() };
                var act = plan[i].Active;
                Edit(t, "x", tmp, cd, (w, b) =>
                {
                    var tb = Bank.MakeTestBank(w, act);
                    foreach (var (n, d) in tb.Blocks) w.Set(n, d);
                    return null;
                });
            }
        }
        // live plans
        var target = cd.Clone();
        var bas = cd.Clone();
        try { Bank.AttenuateOutput(target, 0, -6.0, bas); } catch (ArgumentException) { }
        try { Bank.InvertOutput(target, 2, bas, true); } catch (ArgumentException) { }
        Bank.SetDacAttenuation(target, 3, 12);
        Bank.FixCrc(target);
        t.Eq("live_target", r["live_target"], Diff(cd, target));
        void PlanEq(string name, Func<LivePlan> f)
        {
            var exp = r["live_plans"]![name]!;
            try
            {
                var p = f();
                if (exp["error"] != null) { t.Fail($"plan.{name}", $"Python error {exp["error"]}"); return; }
                t.Eq($"plan.{name}.steps", exp["steps"], Steps(p.Steps));
                t.Eq($"plan.{name}.notes", exp["notes"], p.Notes);
            }
            catch (ArgumentException ex) { t.Eq($"plan.{name}.error", exp["error"], ex.Message); }
        }
        PlanEq("default", () => Live.BankPlan(bas, target));
        PlanEq("full", () => Live.BankPlan(bas, target, full: true));
        PlanEq("skip", () => Live.BankPlan(bas, target, skip: [36, 37, 38, 39]));
        PlanEq("gain3", () => Live.BankPlan(bas, target, maxGainDb: 3.0));
        PlanEq("restore", () => Live.BankPlan(bas, bas, target));
        foreach (var (fname, feats) in new[] { ("bmw", Firmware.BmwFeatures), ("delay", Firmware.DelayFeatures), ("none", (IReadOnlySet<string>)new HashSet<string>()) })
        {
            var exp = r["transfer"]![fname]!;
            var p = Transfer.Plan(feats, bas, target);
            TransferEq(t, $"transfer.{fname}", exp, p);
        }
        // delay mod
        var dm = r["delay"]!;
        int[] groups = [0, 44, 441, 2729], fine = [0, 1, 2, 3, 40, 50, 60, 70, 80, 90, 100, 4];
        try
        {
            var conf = DelayMod.Configure(cd, groups, fine);
            t.Eq("delay.configure", dm["configure"], Diff(cd, conf));
            var st = DelayMod.State(conf);
            t.Eq("delay.state.groups", dm["state"]!["groups"], st.Groups);
            t.Eq("delay.state.fine", dm["state"]!["fine"], st.Fine);
            t.Eq("delay.frames", dm["frames"], Steps(DelayMod.Frames(null, st, new int[12])));
            TransferEq(t, "delay.transfer", dm["transfer"]!, Transfer.Plan(Firmware.DelayFeatures, cd, conf));
            DelayMod.Validate(conf);
        }
        catch (ArgumentException ex) { t.Eq("delay.configure_error", dm["configure_error"], ex.Message); }
        t.Eq("delay.conflicts", dm["conflicts"]!["ok"], DelayMod.ReservedConflicts(cd));
        // files: byte-identical output
        var tmpDir = Directory.CreateTempSubdirectory();
        try
        {
            var files = CodingFiles.Save(Path.Combine(tmpDir.FullName, "x"), cd);
            foreach (var f in files)
                t.Eq("files" + Path.GetExtension(f), r["files"]![Path.GetExtension(f)], FlashImage.Sha256(File.ReadAllBytes(f)));
        }
        finally { tmpDir.Delete(true); }
        foreach (var lr in r["live_record"]!.AsArray())
        {
            int n = Ref.I(lr!["n"]);
            var (i, src, coeff) = Live.RecordData(cd, n);
            t.Eq($"live_record[{n}].src", lr["src"], src);
            t.Eq($"live_record[{n}].frame", lr["frame"], Hex.Of(Live.RecordFrame(i, src, coeff)));
            t.Eq($"live_record[{n}].packet", lr["packet"], Hex.Of(Live.RecordPacket(i, src, coeff)));
            t.Eq($"live_record[{n}].blocks", lr["blocks"], Live.RecordBlocks(n));
            try
            {
                var (cb, peak) = Live.RecordCheck(Bank.FilterCoeffs(cd, n));
                t.Eq($"live_record[{n}].check", lr["check"]!["ok"], new object[] { Hex.Of(cb), peak });
            }
            catch (ArgumentException ex) { t.Eq($"live_record[{n}].check_error", lr["check"]!["error"], ex.Message); }
        }
        t.AssertNone(file);
    }

    static void TransferEq(Ref t, string path, JsonNode exp, TransferPlan p)
    {
        t.Eq(path + ".live", exp["live"], Steps(p.Live));
        t.Eq(path + ".notes", exp["notes"], p.Notes);
        t.Eq(path + ".blocks", exp["blocks"], p.Blocks);
        t.Eq(path + ".restart", exp["restart"], p.Restart);
        t.Eq(path + ".live_error", exp["live_error"], p.LiveError);
    }
}

static class JsonExt
{
    public static JsonArray ToJsonArray(this IEnumerable<JsonNode?> items) => new(items.Select(i => i?.DeepClone()).ToArray());
}
