using System.Reflection;
using System.Text.RegularExpressions;

namespace Dsp2.Core;

public sealed record C02Param(int Block, int Start, int Length, int Mask, string Name,
                              List<(string Variant, byte[] Value)> Values)
{
    public byte[]? ValueOf(string variant) => Values.FirstOrDefault(v => v.Variant == variant).Value;
}

public sealed record CodingValue(string Name, int Block, int Start, int Length, int Mask, string Raw, long Value,
                                 string Label, List<(string Variant, string Hex)> Options, string Human,
                                 string Meaning, string Detail);

public sealed record LoudnessParams(int Threshold, int Num, int Den, int Corner);

/// <summary>BMW coding parameters from DSP_E85.C02 (presets 02/04/05, constants 45/46, filter bank).
/// The file is embedded; <see cref="Load"/> can replace it with another copy.</summary>
public static class Coding
{
    public static readonly string[] Variants = ["e83", "e85", "e86"];
    public static readonly string[] LoudnessParamNames = ["SCHWELLE_LOUDNESS", "GERADENSTEIGUNG_LOUDNESS", "ECKFREQUENZ_LOUDNESS"];

    static List<C02Param>? _all;

    public static IReadOnlyList<C02Param> All => _all ??= Parse(ReadEmbedded());

    public static void Load(string path) => _all = Parse(File.ReadAllText(path, CodingFiles.Cp1252));

    static string ReadEmbedded()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var s = asm.GetManifestResourceStream("Dsp2.Core.DSP_E85.C02.txt")
                      ?? throw new InvalidOperationException("Embedded C02 file missing.");
        using var r = new StreamReader(s, CodingFiles.Cp1252);
        return r.ReadToEnd();
    }

    public static List<C02Param> Parse(string text)
    {
        var o = new List<C02Param>();
        C02Param? cur = null;
        string? last = null;
        var fsw = new Regex(@"^PARZUWEISUNG_FSW : \{([0-9A-F]+)\} ([0-9A-F]+) ([0-9A-F]+) ([0-9A-F]+) \{\} \(([0-9A-F]+)\).*// (\S+)");
        var psw1 = new Regex(@"^PARZUWEISUNG_PSW1 : ([0-9A-F]+) \(([^)]*)\) // (\S+)");
        var psw2 = new Regex(@"^PARZUWEISUNG_PSW2 : \(([^)]*)\)");
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var m = fsw.Match(line);
            if (m.Success)
            {
                cur = new C02Param(Convert.ToInt32(m.Groups[1].Value, 16), Convert.ToInt32(m.Groups[2].Value, 16),
                                   Convert.ToInt32(m.Groups[3].Value, 16), Convert.ToInt32(m.Groups[5].Value, 16),
                                   m.Groups[6].Value, []);
                o.Add(cur);
                last = null;
                continue;
            }
            m = psw1.Match(line);
            if (m.Success && cur != null)
            {
                last = m.Groups[3].Value;
                var val = Hex.Parse(m.Groups[2].Value.Replace(',', ' '));
                int i = cur.Values.FindIndex(v => v.Variant == last);
                if (i >= 0) cur.Values[i] = (last, val); else cur.Values.Add((last, val));
                continue;
            }
            m = psw2.Match(line);
            if (m.Success && cur != null && last != null)
            {
                int i = cur.Values.FindIndex(v => v.Variant == last);
                cur.Values[i] = (last, cur.Values[i].Value.Concat(Hex.Parse(m.Groups[1].Value.Replace(',', ' '))).ToArray());
            }
        }
        return o;
    }

    /// <summary>Parameters of blocks 45/46.</summary>
    public static IEnumerable<C02Param> Params => All.Where(p => p.Block is 0x45 or 0x46);

    static readonly Dictionary<string, string> Meaning = new()
    {
        ["CODIERUNG_ERFOLGT"] = "Coding mark, set = device is coded",
        ["KONF_7_BD_EQUAL"] = "7-band EQ: bit 0 band 1 as filter instead of sub level, bit 1 sub half boost, bit 3 all bands half boost",
        ["MITTENFREQUENZ_BAND1"] = "Centre frequency of the lowest EQ band in Hz (0/FF = 80 Hz); bands 2–7 fixed 200 Hz … 12 kHz",
        ["START_PEGEL_GAE"] = "Start level of speed-dependent equalisation (GAE)",
        ["E85"] = "Vehicle bit Z4 (E85)", ["E83"] = "Vehicle bit X3 (E83)",
        ["CID"] = "Equipment bit CID",
        ["HECKDELAY"] = "Delay of the rear inputs (Timing tab)",
        ["GAL_DEFAULT"] = "Step of speed-dependent volume (GAL)",
        ["EMPF_STATUSMELD"] = "Status message addressee: 01 = requesting unit, 00 = local",
        ["SCHWELLE_LOUDNESS"] = "Loudness threshold (volume step)",
        ["GERADENSTEIGUNG_LOUDNESS"] = "Loudness slope (numerator/denominator)",
        ["ECKFREQUENZ_LOUDNESS"] = "Loudness corner frequency",
        ["GAE_TABELLE"] = "GAE table select (0..3, firmware report section 10)",
        ["PEGELADAPTION"] = "Level adaptation (signed, volume steps) of the digital input against the analog input",
    };

    static readonly Dictionary<string, string> Detail = new()
    {
        ["KONF_7_BD_EQUAL"] =
            "Evidence (RAM $346 = 45:01; all accesses are bit tests, static analysis):\n" +
            "Bit 0 set: band 1 stays a normal EQ band. Bit 0 clear: the boost of band 1 is taken out of the EQ " +
            "(band 1 = 0) and applied as level offset to the outputs of flag group 1, i.e. subwoofers 10/11 " +
            "(39:8BA7, offset $2D4 in the volume calculation 38:A74C).\n" +
            "Bit 1 (only with bit 0 = 0): the subwoofer offset is half the boost (39:8BB1, 39:948A).\n" +
            "Bit 3: all 7 EQ bands use half the boost (39:8BCD).\n" +
            "The status message to the radio undoes the halving (3E:55C1), so the radio always sees the set values. " +
            "Bit 2 and bits 4–7 are never tested; the BMW default 11 sets bit 0 and the unused bit 4.\n" +
            "Not measured: dB per EQ step and the sign of the offset.",
        ["MITTENFREQUENZ_BAND1"] =
            "Evidence: RAM $347 (copy of 45:02), read at 38:B39C. The value is the centre frequency of the lowest of " +
            "the 7 EQ bands in Hz (1..254); 00 or FF means 80 Hz. Bands 2–7 are fixed at 200, 500, 1000, 2000, 5000 " +
            "and 12000 Hz.\nHypothesis: the band levels come from the radio via the bus; the coding only places the lowest band.",
        ["PEGELADAPTION"] =
            "Evidence: RAM $358 (copy of 46:03), negated to $276 at 39:9241 and added to the volume step while the " +
            "digital input (AK4112B) is the source. Signed: FC = −4 steps.\n" +
            "Purpose (hypothesis): balance the level of the digital source against the analog input. dB per step not measured.",
        ["EMPF_STATUSMELD"] =
            "Evidence: RAM $34C (copy of 45:07), bit 0 tested at 3E:557B. Set (01): the address from $189 is copied to " +
            "$3A5, so the status message goes to the requesting unit. Clear (00): answer without this addressing (local).\n" +
            "Affects only the bus answer, not the sound.",
    };

    /// <summary>Writes a C02 parameter: bytes, for bit parameters 0/1.</summary>
    public static void SetValue(CodingData cd, string name, byte[] raw)
    {
        var p = All.FirstOrDefault(x => x.Name == name);
        if (p == null || !cd.Contains(p.Block)) throw new ArgumentException($"Parameter {name} not in the loaded data.");
        var b = (byte[])cd[p.Block].Clone();
        if (p.Mask != 0xFF)
        {
            bool on = raw.Length > 0 && raw[0] != 0;
            b[p.Start] = on ? (byte)(b[p.Start] | p.Mask) : (byte)(b[p.Start] & ~p.Mask & 0xFF);
        }
        else
        {
            if (raw.Length != p.Length) throw new ArgumentException($"{name}: {p.Length} byte(s) expected.");
            raw.CopyTo(b, p.Start);
        }
        cd.Set(p.Block, b);
    }

    /// <summary>Sets all C02 parameters to the BMW defaults of e83, e85 or e86 (presets, constants,
    /// whole filter bank). Vehicle bits: e85/e86 = E85 on, e83 = E83 on; CID stays. CRC fixed.</summary>
    public static List<string> Reset(CodingData cd, string variant)
    {
        if (!Variants.Contains(variant)) throw new ArgumentException("Variant e83, e85 or e86 expected.");
        var changed = new List<string>();
        foreach (var p in All)
        {
            if (!cd.Contains(p.Block)) continue;
            byte[] raw;
            if (p.ValueOf(variant) is { } v) raw = v;
            else if (p.Name is "E85" or "E83") raw = [(byte)((p.Name == "E83") == (variant == "e83") ? 1 : 0)];
            else continue;
            var before = cd[p.Block];
            SetValue(cd, p.Name, raw);
            if (!cd[p.Block].AsSpan().SequenceEqual(before)) changed.Add(p.Name);
        }
        if (Bank.Stream(cd) != null) Bank.FixCrc(cd);
        return changed;
    }

    static int Signed(byte b) => (b & 0x80) != 0 ? b - 256 : b;

    public static string Human(string name, byte[] raw) => name switch
    {
        "HECKDELAY" => $"{Timing.HeckdelaySamples(raw[0])} Abtastwerte = {Timing.HeckdelaySamples(raw[0]) / Biquad.FsDefault * 1000:F2} ms",
        "SCHWELLE_LOUDNESS" => $"volume step {raw[0]}",
        "GERADENSTEIGUNG_LOUDNESS" when raw[1] != 0 => $"{raw[0]}/{raw[1]} = {(double)raw[0] / raw[1]:F2}",
        "ECKFREQUENZ_LOUDNESS" => $"{raw.Aggregate(0L, (a, b) => (a << 8) | b)} Hz",
        "GAE_TABELLE" => $"Tabelle {raw[0]}",
        "MITTENFREQUENZ_BAND1" => raw[0] is not (0 or 0xFF) ? $"{raw[0]} Hz" : "80 Hz (Vorgabe)",
        "PEGELADAPTION" => $"{Signed(raw[0]):+0;-0;+0} steps",
        "START_PEGEL_GAE" => $"{Signed(raw[0]):+0;-0;+0}",
        "KONF_7_BD_EQUAL" => ((raw[0] & 1) != 0 ? "band 1 as filter" : "band 1 as sub level" + ((raw[0] & 2) != 0 ? " (half)" : ""))
                             + ((raw[0] & 8) != 0 ? ", EQ halb" : ""),
        "GAL_DEFAULT" => $"step {raw[0] + 1}",
        _ => "",
    };

    /// <summary>C02 parameters of blocks 45/46 with current value and matching variant.</summary>
    public static List<CodingValue> Values(CodingData cd)
    {
        var o = new List<CodingValue>();
        foreach (var p in Params)
        {
            var b = cd.Get(p.Block);
            if (b == null || p.Start + p.Length > b.Length) continue;
            var raw = b[p.Start..(p.Start + p.Length)];
            long value;
            string label;
            if (p.Mask != 0xFF)
            {
                value = (raw[0] & p.Mask) != 0 ? 1 : 0;
                label = p.Values.FirstOrDefault(v => (v.Value[0] != 0) == (value != 0)).Variant ?? "";
            }
            else
            {
                label = p.Values.FirstOrDefault(v => v.Value.AsSpan().SequenceEqual(raw)).Variant ?? "";
                value = raw.Aggregate(0L, (a, x) => (a << 8) | x);
            }
            o.Add(new CodingValue(p.Name, p.Block, p.Start, p.Length, p.Mask, Hex.Of(raw), value, label,
                                  p.Values.Select(v => (v.Variant, Hex.Of(v.Value))).ToList(), Human(p.Name, raw),
                                  Meaning.GetValueOrDefault(p.Name, ""), Detail.GetValueOrDefault(p.Name, "")));
        }
        return o;
    }

    public static LoudnessParams? Loudness(CodingData cd)
    {
        var b = cd.Get(Timing.ConstBlock);
        if (b == null || b.Length < 13) return null;
        return new LoudnessParams(b[8], b[9], b[10], (b[11] << 8) | b[12]);
    }

    /// <summary>Loudness boost at volume step (39:85F7): (step - threshold) * slope, 0..20.</summary>
    public static double LoudnessBoost(LoudnessParams? p, double step)
    {
        if (p == null || p.Den == 0) return 0.0;
        return Math.Max(0.0, Math.Min(20.0, (step - p.Threshold) * p.Num / (double)p.Den));
    }

    public static void SetLoudness(CodingData cd, int? threshold = null, int? num = null, int? den = null, int? corner = null)
    {
        var b = (byte[])cd[Timing.ConstBlock].Clone();
        if (threshold is int t) b[8] = (byte)t;
        if (num is int n) b[9] = (byte)n;
        if (den is int d)
        {
            if (d < 1 || d > 255) throw new ArgumentException("Denominator 1..255.");
            b[10] = (byte)d;
        }
        if (corner is int c)
        {
            if (c < 50 || c > 400) throw new ArgumentException("Corner frequency 50..400 Hz (clamped by the firmware).");
            b[11] = (byte)(c >> 8);
            b[12] = (byte)c;
        }
        cd.Set(Timing.ConstBlock, b);
    }
}
