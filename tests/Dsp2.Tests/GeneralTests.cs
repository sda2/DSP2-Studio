using System.Text.Json.Nodes;
using Dsp2.Core;

namespace Dsp2.Tests;

public class GeneralTests
{
    static readonly JsonObject G = Ref.Load("general.json");

    static FilterType FromPy(string name) => Enum.GetValues<FilterType>().First(t => t.PyName() == name);

    static object?[] Analysis(BiquadAnalysis a) => [a.Type.PyName(), a.F0, a.Q, a.Gain, a.Dc, a.Ny, a.Stable];
    static readonly string[] AnalysisKeys = ["typ", "f0", "Q", "gain", "dc", "ny", "stable"];

    [Fact]
    public void DesignAnalyseQuantise()
    {
        var t = new Ref();
        foreach (var e in G["design"]!.AsArray())
        {
            var typ = FromPy(Ref.S(e!["typ"])!);
            double f0 = e["f0"]!.GetValue<double>(), q = e["q"]!.GetValue<double>(), gain = e["gain"]!.GetValue<double>();
            string p = $"design {typ} {f0} {q} {gain}";
            Coeffs c;
            try { c = Biquad.Design(typ, f0, q, gain); }
            catch (ArgumentException ex) { t.Eq(p + ".error", e["error"], ex.Message); continue; }
            t.Eq(p, e["coeff"], c.ToArray());
            var a = Analysis(Biquad.Analyse(c));
            for (int i = 0; i < a.Length; i++) t.Eq($"{p}.analyse.{AnalysisKeys[i]}", e["analyse"]![AnalysisKeys[i]], a[i], 1e-9, 1e-9);
            try
            {
                var (raw, qq) = Biquad.Quantize(c);
                t.Eq(p + ".quantize", e["quantize"]!["ok"], new object[] { raw, qq.ToArray() });
            }
            catch (ArgumentException ex) { t.Eq(p + ".quantize_error", e["quantize"]!["error"], ex.Message); }
            try
            {
                var (cb, peak) = Live.RecordCheck(c);
                t.Eq(p + ".live", e["live_check"]!["ok"], new object[] { Hex.Of(cb), peak });
            }
            catch (ArgumentException ex) { t.Eq(p + ".live_error", e["live_check"]!["error"], ex.Message); }
        }
        var de = G["design_errors"]!.AsArray();
        void Err(int i, Action a)
        {
            try { a(); t.Fail($"design_errors[{i}]", "no error"); }
            catch (ArgumentException ex) { t.Eq($"design_errors[{i}]", de[i]!["error"], ex.Message); }
        }
        Err(0, () => Biquad.Design(FilterType.PeakEq, 0.0));
        Err(1, () => Biquad.Design(FilterType.PeakEq, 30000.0));
        Err(2, () => Biquad.Design(FilterType.PeakEq, 100.0, 0.0));
        var qe = G["quantize_errors"]!.AsArray();
        var qc = new[] { new Coeffs(5, 0, 0, 0, 0), new Coeffs(1, 0, 0, 0, 1), new Coeffs(1, 0, 0, -2.5, 0.99) };
        for (int i = 0; i < qc.Length; i++)
        {
            try { Biquad.Quantize(qc[i]); t.Fail($"quantize_errors[{i}]", "no error"); }
            catch (ArgumentException ex) { t.Eq($"quantize_errors[{i}]", qe[i]!["error"], ex.Message); }
        }
        foreach (var e in G["max_transfer_error"]!.AsArray())
        {
            var o = Coeffs.From(e!["o"]!.AsArray().Select(x => x!.GetValue<double>()).ToArray());
            var c = Coeffs.From(e["c"]!.AsArray().Select(x => x!.GetValue<double>()).ToArray());
            t.Eq("mte", e["r"], Biquad.MaxTransferError(o, c, e["s"]!.GetValue<double>()));
        }
        t.AssertNone("design");
    }

    [Fact]
    public void Conversions()
    {
        var t = new Ref();
        double[] ms = [0, 0.01, 0.0227, 0.0453, 0.05, 1.0, 1.5, 3.0, 3.016, 3.03, 5.0, -1];
        var hv = G["heckdelay_value"]!.AsArray();
        for (int i = 0; i < ms.Length; i++)
        {
            try { t.Eq($"heckdelay_value({ms[i]})", hv[i]!["ok"], Timing.HeckdelayValue(ms[i])); }
            catch (ArgumentException ex) { t.Eq($"heckdelay_value({ms[i]})", hv[i]!["error"], ex.Message); }
        }
        t.Eq("heckdelay_samples", G["heckdelay_samples"], new[] { 0, 1, 2, 0x83, 0x84, 0x85, 0xFF }.Select(Timing.HeckdelaySamples).ToList());
        string[] ss = ["0", "1", "1,5", "0.0113378", "0.011337868", "61.882", "2.5", "", "-1", "x"];
        var ds = G["delay_samples"]!.AsArray();
        for (int i = 0; i < ss.Length; i++)
        {
            try { t.Eq($"samples('{ss[i]}')", ds[i]!["ok"], DelayMod.Samples(ss[i])); }
            catch (ArgumentException) { if (ds[i]!["error"] == null) t.Fail($"samples('{ss[i]}')", "C# error, Python ok"); }
        }
        foreach (var e in G["classify"]!.AsArray())
            t.Eq("classify", e![2], Bank.ClassifyBand(e[0]!.GetValue<double>(), e[1]!.GetValue<double>()));
        t.Eq("log_freqs", G["log_freqs"], Biquad.LogFreqs(7, 10.0, 1000.0));
        foreach (var (k, v) in G["display"]!.AsObject()) t.Eq($"display('{k}')", v, Names.Display(k));
        t.AssertNone("conversions");
    }

    [ResearchFact]
    public void FramesAndDecoders()
    {
        var t = new Ref();
        var f = G["frames"]!;
        t.Eq("ident", f["ident"], Hex.Of(Ds2.Build(Ds2.CmdIdent)));
        t.Eq("read_45", f["read_45"], Hex.Of(Ds2.Build(Ds2.CmdReadBlock, 0x45)));
        t.Eq("mem", f["mem"], Hex.Of(Ds2.Build(Ds2.CmdReadMem, 1, 0x3E, 0x40, 0x05, 3)));
        t.Eq("group", f["group"], Hex.Of(DelayMod.GroupFrame([1, 2, 3, 2729])));
        t.Eq("fine", f["fine"], DelayMod.FineFrames(Enumerable.Range(0, 12).ToList()).Select(x => Hex.Of(x)).ToList());
        t.Eq("host_x", f["host_x"], Hex.Of(DelayMod.HostPacket('X', 7, 2, [5, 6])));
        t.Eq("ident_dry", G["ident"], Device.Identify(new DryLink()));
        var faults = Device.DecodeFaults([3, 0x04, 0x21, 0x09, 0x02, 0x55, 0x3F]);
        var ef = G["faults_decode"]!.AsArray();
        for (int i = 0; i < faults.Count; i++)
            t.Eq($"fault[{i}]", new JsonArray(ef[i]!["code"]?.DeepClone(), ef[i]!["status"]?.DeepClone(), ef[i]!["active"]?.DeepClone(),
                                              ef[i]!["count"]?.DeepClone(), ef[i]!["text"]?.DeepClone()),
                 new object[] { faults[i].Code, faults[i].Status, faults[i].Active, faults[i].Count, faults[i].Text });
        byte[][] prot =
        [
            [0x90, 0xA0, 0xB0, 0x10, 0x80, 0x90, 0x20], [0x90, 0xA0, 0xB0, 0xC3, 0x80, 0x90, 0x20],
            [0x90, 0xA0, 0xB0, 0xB5, 0x80, 0x90, 0x20], [0x90, 0xA0, 0xB0, 0xA5, 0x80, 0x90, 0x20],
            [0x90, 0xA0, 0xB0, 0x10, 0x80, 0x90, 0x95],
        ];
        for (int i = 0; i < prot.Length; i++)
            t.Eq($"protection[{i}]", G["protection"]![i]!["state"], Device.DecodeProtection(prot[i]).State);
        var lvl = new List<byte[]>
        {
            Enumerable.Range(0, 21).Select(i => (byte)i).ToArray(),
            Enumerable.Range(100, 21).Select(i => (byte)i).ToArray(),
            Enumerable.Range(0, 21).Select(i => (byte)((200 + i) % 256)).ToArray(),
        };
        t.Eq("level_text", G["level"]!["text"], Device.LevelText(Device.DecodeLevel(lvl)));
        var mi = G["mod_info"]!;
        var raw = Firmware.BuildModInfo(1, 0, 2, [2, 6, 3], ["delay2", "raw_host", "live_bank", "rx_guard"], 9138102, 20261203);
        t.Eq("mod_info.raw", mi["raw"], Hex.Of(raw));
        var parsed = Firmware.ParseModInfo(raw)!;
        t.Eq("mod_info.version", mi["parsed"]!["version"], parsed.Version);
        t.Eq("mod_info.part", mi["parsed"]!["part"], parsed.Part);
        t.Eq("mod_info.date", mi["parsed"]!["date"], parsed.Date);
        t.Eq("mod_info.features", mi["parsed"]!["features"], parsed.Features.Order(StringComparer.Ordinal).ToList());
        var c02 = G["c02"]!.AsArray();
        t.Eq("c02.count", c02.Count, Coding.All.Count);
        for (int i = 0; i < Math.Min(c02.Count, Coding.All.Count); i++)
        {
            var p = Coding.All[i];
            t.Eq($"c02[{i}]", new JsonArray(c02[i]!["block"]?.DeepClone(), c02[i]!["start"]?.DeepClone(), c02[i]!["length"]?.DeepClone(),
                                            c02[i]!["mask"]?.DeepClone(), c02[i]!["name"]?.DeepClone(), c02[i]!["values"]?.DeepClone()),
                 new object[] { p.Block, p.Start, p.Length, p.Mask, p.Name, p.Values.Select(v => new object[] { v.Variant, Hex.Of(v.Value) }).ToList() });
        }
        foreach (var im in G["images"]!.AsArray())
        {
            var img = File.ReadAllBytes(Path.Combine(Ref.Root, Ref.S(im!["file"])!));
            string n = Ref.S(im["file"])!;
            t.Eq(n + ".crc", im["crc"], FlashImage.Crc(img));
            t.Eq(n + ".stored", im["stored"], FlashImage.StoredCrc(img));
            var (sw, di, ci) = FlashImage.Ident(img);
            t.Eq(n + ".ident", im["ident"], new[] { sw, di, ci });
            var prof = Firmware.ImageProfile(img);
            t.Eq(n + ".profile", im["profile"], prof.Id);
            t.Eq(n + ".summary", im["summary"], prof.Summary());
        }
        t.AssertNone("frames");
    }
}
