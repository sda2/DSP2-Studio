namespace Dsp2.Core;

/// <summary>Rear delay (report section 21): block 45 byte 5 → RAM $34A → 38:B813 (clamped to $84)
/// → Y:$DD of target 2. Target 2 delays the receive words 2/3 (rx2/rx3) through two ring buffers
/// with Y:$DD+1 places; 0 = off. The sum path reads words 0/1 if block 42 byte 2 bit 1 is set,
/// otherwise the delayed words 2/3.</summary>
public static class Timing
{
    public const int ConstBlock = 0x45, HeckdelayByte = 5, HeckdelayMax = 0x84;
    public const int SumSrcBlock = 0x42, SumSrcByte = 2;
    public const double SpeedOfSound = 343.0;
    static readonly Dictionary<int, int> DelaySwap = new() { [52] = 54, [53] = 55, [54] = 52, [55] = 53 };

    public static int HeckdelaySamples(int value)
    {
        int n = Math.Min(value, HeckdelayMax);
        return n != 0 ? n + 1 : 0;
    }

    /// <summary>Coding value for a delay in ms, rounded to whole samples (half to even, like Python).</summary>
    public static int HeckdelayValue(double ms, double fs = Biquad.FsDefault)
    {
        int samples = (int)Biquad.RoundEven(ms * fs / 1000);
        if (samples <= 0) return 0;
        if (samples < 2 || samples > HeckdelayMax + 1)
            throw new ArgumentException($"Rear delay range is {2000 / fs:F3} to {(HeckdelayMax + 1) * 1000 / fs:F3} ms (or 0 = off).");
        return samples - 1;
    }

    public static RearDelay? RearDelay(CodingData cd, double fs = Biquad.FsDefault)
    {
        var b = cd.Get(ConstBlock);
        if (b == null || b.Length <= HeckdelayByte) return null;
        int v = b[HeckdelayByte];
        int s = HeckdelaySamples(v);
        var src = cd.Get(SumSrcBlock);
        bool? sumFront = src != null && src.Length > SumSrcByte ? (src[SumSrcByte] & 0x02) != 0 : null;
        var delayed = new HashSet<string> { "rx2", "rx3" };
        if (sumFront == false) delayed.UnionWith(["sum0", "sum1"]);
        var outs = Bank.Stream(cd) != null
            ? Bank.SignalGraph(cd).Where(o => delayed.Contains(o.Source.RootName)).Select(o => o.Output).ToList()
            : new List<int>();
        return new RearDelay(v, s, s * 1000 / fs, s / fs * SpeedOfSound, v > HeckdelayMax, sumFront, outs);
    }

    public static int SetHeckdelay(CodingData cd, double ms, double fs = Biquad.FsDefault)
    {
        var b = cd.Get(ConstBlock);
        if (b == null || b.Length <= HeckdelayByte) throw new ArgumentException("Block 45 is missing in the data.");
        int v = HeckdelayValue(ms, fs);
        var nb = (byte[])b.Clone();
        nb[HeckdelayByte] = (byte)v;
        cd.Set(ConstBlock, nb);
        return v;
    }

    /// <summary>True/false whether output k runs through the rear delay; null without input/unknown.
    /// Outputs starting at rx2/rx3 are delayed, rx0/rx1 not; the sum path follows block 42.</summary>
    public static bool? OutputHeckdelay(CodingData cd, int k)
    {
        string src = Bank.SignalGraph(cd)[k].Source.RootName;
        if (src is "rx2" or "rx3") return true;
        if (src is "rx0" or "rx1") return false;
        if (src is "sum0" or "sum1")
        {
            var b = cd.Get(SumSrcBlock);
            if (b == null || b.Length <= SumSrcByte) return null;
            return (b[SumSrcByte] & 0x02) == 0;
        }
        return null;
    }

    /// <summary>Puts output k on the delayed (on) or undelayed word. Normal outputs: the chain input is
    /// swapped rx0↔rx2 / rx1↔rx3, first in the routing-1 channel, otherwise at the source of the first
    /// record; only a place that belongs to output k alone is changed. Sum path: block 42 byte 2 bit 1,
    /// valid for all outputs on the sum path. Returns the affected outputs.</summary>
    public static List<int> SetOutputHeckdelay(CodingData cd, int k, bool on)
    {
        var cur = OutputHeckdelay(cd, k) ?? throw new ArgumentException($"Output {k} has no input that can be delayed.");
        if (cur == on) return [];
        var graph = Bank.SignalGraph(cd);
        var o = graph[k];
        if (o.Source.RootName.StartsWith("sum"))
        {
            var b = (byte[])cd[SumSrcBlock].Clone();
            b[SumSrcByte] = on ? (byte)(b[SumSrcByte] & ~0x02) : (byte)(b[SumSrcByte] | 0x02);
            cd.Set(SumSrcBlock, b);
            return graph.Where(g => g.Source.Text.Contains("sum")).Select(g => g.Output).ToList();
        }
        var (map1, map2, slots) = Bank.Routing(cd)!.Value;
        int reader = o.Chain.Count > 0 ? Bank.RecordSourceOffset(o.Chain[0]) : Bank.Route2Base + k;
        int entry = o.Chain.Count > 0 ? slots[o.Chain[0]] : map2[k];
        int rx = entry < 12 ? map1[entry] : entry;
        var candidates = new List<(int Off, int Val)>();
        if (entry < 12) candidates.Add((entry, DelaySwap[rx]));
        candidates.Add((reader, DelaySwap[rx]));
        var before = Enumerable.Range(0, Bank.NOut).Select(j => OutputHeckdelay(cd, j)).ToArray();
        foreach (var (off, val) in candidates)
        {
            var trial = cd.Clone();
            Bank.Poke(trial, off, [(byte)val]);
            var after = Enumerable.Range(0, Bank.NOut).Select(j => OutputHeckdelay(trial, j)).ToArray();
            if (after[k] == on && Enumerable.Range(0, Bank.NOut).All(j => j == k || after[j] == before[j]))
            {
                Bank.Poke(cd, off, [(byte)val]);
                return [k];
            }
        }
        throw new ArgumentException($"The input of output {k} is shared with other outputs; " +
                                    "separate it in Advanced → Routing first.");
    }
}

public sealed record T1Line(int Y, int Samples, double Ms);
public sealed record T1Diffusor(int Y, double Value);
public sealed record T1Preset(int Index, string Name, double Damp1, double Damp2, double[] Mix, int Line0, double Line0Ms);
public sealed record T1Step(int Step, double WetFront, double WetRear, double DryFront, double DryRear, double Effect);
public sealed record T1Params(List<T1Line> Lines, List<T1Diffusor> Diffusors, List<T1Preset> Presets, List<T1Step> Steps, string Rest);

/// <summary>DSP target 1: manufacturer data in the internal blocks 12..1A (CPU $3236..$334C), sent by
/// 38:BCA8, 38:BD0E, 38:B651, 38:B696 (DSP report section 16). Not in the BMW coding file.</summary>
public static class Target1
{
    public const int First = 0x12, Last = 0x1A, Cpu = 0x3236;
    public static readonly string[] PresetNames = ["Concert (Radio 0/1/7)", "Jazzclub (2)", "Church (3)", "Memory (4-6)"];
    public static readonly (string Name, string Text, int? Block)[] SignalPath =
    [
        ("Input", "Bit 0=1: slots 0/4 (analog), bit 0=0: slots 2/6 (digital, AK4112B RX1)", 0),
        ("Level control", "Detector and control, X:$13B..", 19),
        ("Volume", "X:$18 (MCU 38:A6BA)", null),
        ("Bass/treble", "First-order filters X:$112.. / X:$115..", 20),
        ("Extra filters", "2 biquads per channel X:$108..", 21),
        ("7-band EQ", "7 biquads per channel X:$118.. (CID radio)", 22),
        ("Surround", "12 lines in external SRAM, diffusors, mix", 23),
        ("Output", "X:$8..$F -> TX slots 0..7 (front L/R, rear L/R ...)", null),
    ];

    /// <summary>Blocks 12..1A as 279 bytes or null.</summary>
    public static byte[]? Stream(CodingData cd)
    {
        var o = new List<byte>();
        for (int n = First; n <= Last; n++)
        {
            var d = cd.Get(n);
            if (d == null || d.Length != 31) return null;
            o.AddRange(d);
        }
        return o.ToArray();
    }

    public static double Db20(double v) => v != 0 ? 20 * Math.Log10(Math.Abs(v)) : double.NegativeInfinity;

    public static T1Params? Params(CodingData cd, double fs = Biquad.FsDefault)
    {
        var s = Stream(cd);
        if (s == null) return null;
        static int At(int cpu) => cpu - Cpu;
        var lines = Enumerable.Range(0, 11).Select(i =>
        {
            int n = S24.Read(s, At(0x3236) + 3 * i);
            return new T1Line(0xAC + i, n, n / fs * 1000);
        }).ToList();
        var diff = Enumerable.Range(0, 11).Select(i => new T1Diffusor(0xB8 + i, S24.Q23(s, At(0x3257) + 3 * i))).ToList();
        var presets = PresetNames.Select((name, k) =>
        {
            int b = At(0x3278) + 18 * k;
            var w = Enumerable.Range(0, 6).Select(j => S24.Q23(s, b + 3 * j)).ToArray();
            int l0 = S24.Read(s, b + 15);
            return new T1Preset(k, name, w[0], w[1], w[2..5], l0, l0 / fs * 1000);
        }).ToList();
        var steps = Enumerable.Range(0, 8).Select(k => new T1Step(k,
            S24.Q23(s, At(0x32C0) + 3 * k), S24.Q23(s, At(0x32D8) + 3 * k),
            S24.Q23(s, At(0x32F0) + 3 * k), S24.Q23(s, At(0x3308) + 3 * k), S24.Q23(s, At(0x3320) + 3 * k))).ToList();
        return new T1Params(lines, diff, presets, steps, Hex.Of(s.AsSpan(At(0x3338))));
    }
}
