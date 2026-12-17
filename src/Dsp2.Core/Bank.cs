using System.Numerics;

namespace Dsp2.Core;

public enum SourceKind { Loop, Channel, Direct }

/// <summary>Start of an output path: the pool index at the chain entry and the input it comes from.
/// Python text form: 'Schleife' (loop), 'ch4&lt;-rx0' (channel), 'rx0'/'sum0'/'null' (direct).</summary>
public readonly record struct PathSource(SourceKind Kind, int Pool, int Root)
{
    public string Text => Kind switch
    {
        SourceKind.Loop => "Schleife",
        SourceKind.Channel => $"{Bank.PoolName(Pool)}<-{Bank.PoolName(Root)}",
        _ => Bank.PoolName(Pool),
    };

    /// <summary>Input name (text after '&lt;-'): rx0..rx3, sum0/1, null, ch.., or 'Schleife'.</summary>
    public string RootName => Kind == SourceKind.Loop ? "Schleife" : Bank.PoolName(Root);
    public string Display => Kind == SourceKind.Loop ? "loop" : Kind == SourceKind.Direct && Pool == Bank.PoolZero ? "muted" : Text;
    public bool IsNull => Kind == SourceKind.Direct && Pool == Bank.PoolZero;
    public bool IsSum => RootName.StartsWith("sum");
}

public sealed record OutputPath(int Output, int Line, int Slot, PathSource Source,
                                IReadOnlyList<int> Chain, IReadOnlyList<int> Lag);

public sealed record FilterRecord(int N, int Offset, (byte Tag1, byte Src)? Tag, Coeffs Coeff, string Src,
                                  IReadOnlyList<int> Outputs, int Eeprom, BiquadAnalysis Analysis, string? Role = null)
{
    public FilterType Type => Analysis.Type;
}

public sealed record DacLevel(int K, string Chip, int Reg, int Raw, double Mdb, int Db);
public sealed record ChannelFlag(int Output, byte Raw, string Side, string Zone, int Group);
public sealed record OutputRole(int Output, string Role, (double Lo, double Hi)? Band, string Source, int Pair);
public sealed record RoutingReport(List<List<int>> Cycles, List<int> Lag, List<int> Free, List<int> Silent);
public sealed record RearDelay(int Value, int Samples, double Ms, double M, bool Clamped, bool? SumFront, List<int> Outputs);
public sealed record TestStep(string Name, List<int> Active, string Why);

/// <summary>Filter bank of DSP target 2 (blocks 47..7D = 880-byte stream, evidence in
/// research report DSP_PROGRAMMANALYSE_2026-10-22 (not published)):
/// 0..11 routing 1 (channel k ← pool), 12..23 routing 2 (output k ← pool), 24..703 40 records
/// [tag][source][b0 b1 b2 a1 a2 Q3.21], 704..727 DAC levels, 728..739 channel flags, 740..754
/// sum path limiter, 756..845 sum path biquads, 853..872 bass branch, 878..879 CRC.
/// Pool: 0..11 channels, 12..51 biquads, 52..55 rx0..rx3, 56/57 sum path, 58 always zero.</summary>
public static class Bank
{
    public const int FirstBlock = 0x47, LastBlock = 0x7D, CrcFieldOffset = 14, StreamLength = 880;
    public const int HeaderLen = 24, RecLen = 17, NRec = 40, NOut = 12, PoolZero = 58, Route2Base = 12;
    public const int LevelBase = HeaderLen + NRec * RecLen;   // 704
    public const int NPairs = 6, FlagsOffset = 728, DacMaxDb = 60;
    public const int BassGainOffset = 853, BassTargetOffset = 871;
    public static readonly int[] TailFilterOffsets = [756, 771, 786, 801, 816, 831, 856];
    public static readonly string[] TailRoles = ["Summenpfad 1", "Summenpfad 2", "Summenpfad 3", "Summenpfad 4",
                                                 "Summenpfad 5", "Summenpfad 6", "Basszweig"];
    public static readonly (int Line, int Slot)[] OutputTx =
        [(0, 0), (0, 4), (0, 1), (0, 5), (0, 2), (0, 6), (1, 0), (1, 4), (1, 1), (1, 5), (1, 2), (1, 6)];
    public static readonly Dictionary<int, string> KnownBanks = new() { [0x30D9] = "E83", [0xB85B] = "E85", [0xABD4] = "E86" };

    public static bool IsValidPool(int p) => (p >= 0 && p <= 57) || p == PoolZero;

    // ------------------------------------------------------------------ stream --

    /// <summary>0x4700..0x7D0F as 880 bytes, or null if a block is missing or not 16 bytes.
    /// Cached per <see cref="CodingData.Version"/>; do not modify the returned array.</summary>
    public static byte[]? Stream(CodingData cd)
    {
        Refresh(cd);
        return cd.CachedStream;
    }

    static void Refresh(CodingData cd)
    {
        if (cd.CacheVersion == cd.Version) return;
        byte[]? s = new byte[StreamLength];
        for (int n = FirstBlock; n <= LastBlock; n++)
        {
            var d = cd.Get(n);
            if (d == null || d.Length != 16) { s = null; break; }
            d.CopyTo(s, (n - FirstBlock) * 16);
        }
        cd.CachedStream = s;
        cd.CachedGraph = null;
        cd.CacheVersion = cd.Version;
    }

    static byte[] Need(CodingData cd) => Stream(cd) ?? throw new ArgumentException("Filter bank incomplete (blocks 47..7D).");

    public static (int Block, int Index) OffsetToBlock(int off) => (FirstBlock + off / 16, off % 16);

    public static byte[] Peek(CodingData cd, int off, int n) => Need(cd).AsSpan(off, n).ToArray();

    /// <summary>Writes bytes at a position of the filter bank stream.</summary>
    public static void Poke(CodingData cd, int off, ReadOnlySpan<byte> data)
    {
        var buf = new Dictionary<int, byte[]>();
        for (int i = 0; i < data.Length; i++)
        {
            var (b, k) = OffsetToBlock(off + i);
            if (!buf.TryGetValue(b, out var arr)) buf[b] = arr = (byte[])cd[b].Clone();
            arr[k] = data[i];
        }
        foreach (var (b, arr) in buf) cd.Set(b, arr);
    }

    // --------------------------------------------------------------------- CRC --

    /// <summary>(calculated, stored) or null.</summary>
    public static (ushort Calc, ushort Stored)? CheckCrc(CodingData cd)
    {
        var s = Stream(cd);
        if (s == null) return null;
        return (Crc16Arc.Compute(s.AsSpan(0, StreamLength - 2)), (ushort)((s[^2] << 8) | s[^1]));
    }

    /// <summary>Writes the correct CRC. Returns (old, new) or null.</summary>
    public static (ushort Old, ushort New)? FixCrc(CodingData cd)
    {
        var r = CheckCrc(cd);
        if (r is not var (calc, stored)) return null;
        if (calc != stored)
        {
            var last = (byte[])cd[LastBlock].Clone();
            last[CrcFieldOffset] = (byte)(calc >> 8);
            last[CrcFieldOffset + 1] = (byte)calc;
            cd.Set(LastBlock, last);
        }
        return (stored, calc);
    }

    /// <summary>Keeps the CRC valid after an edit, but only if the baseline CRC was valid
    /// (a deliberately broken CRC of a loaded file stays broken). Returns true if fixed.</summary>
    public static bool KeepCrc(CodingData cd, CodingData? baseline)
    {
        var b = baseline == null ? null : CheckCrc(baseline);
        var r = CheckCrc(cd);
        if (b is not var (bc, bs) || bc != bs || r is not var (c, s) || c == s) return false;
        FixCrc(cd);
        return true;
    }

    public static string? DetectVariant(CodingData cd)
    {
        var r = CheckCrc(cd);
        if (r is not var (c, s) || c != s) return null;
        return KnownBanks.GetValueOrDefault(s);
    }

    // ----------------------------------------------------------------- decoder --

    public static string PoolName(int p)
    {
        if (p < 12) return $"ch{p}";
        if (p < 52) return $"bq{p - 12}";
        return p switch { 52 => "rx0", 53 => "rx1", 54 => "rx2", 55 => "rx3", 56 => "sum0", 57 => "sum1", PoolZero => "null", _ => $"?{p}" };
    }

    public static int RecordCoeffOffset(int n) => HeaderLen + n * RecLen + 2;
    public static int RecordSourceOffset(int n) => HeaderLen + n * RecLen + 1;
    static int Eeprom(int off) => 0x4700 + off / 16 * 0x100 + off % 16;

    /// <summary>Stream offset of the 5 coefficients: records 0..39, extra biquads 40..46.</summary>
    public static int CoeffOffset(int n)
    {
        if (n >= 0 && n < NRec) return RecordCoeffOffset(n);
        if (n >= NRec && n < NRec + TailFilterOffsets.Length) return TailFilterOffsets[n - NRec];
        throw new ArgumentException("Filter number 0..46 expected.");
    }

    static Coeffs ReadCoeffs(byte[] s, int off)
        => new(S24.Q21(s, off), S24.Q21(s, off + 3), S24.Q21(s, off + 6), S24.Q21(s, off + 9), S24.Q21(s, off + 12));

    public static Coeffs FilterCoeffs(CodingData cd, int n) => ReadCoeffs(Need(cd), CoeffOffset(n));

    public static List<FilterRecord> DecodeFilters(CodingData cd, double fs = Biquad.FsDefault)
    {
        var s = Stream(cd);
        if (s == null) return [];
        var outs = RecordOutputs(cd);
        var o = new List<FilterRecord>();
        for (int n = 0; n < NRec; n++)
        {
            int off = HeaderLen + n * RecLen;
            var k = ReadCoeffs(s, off + 2);
            var an = k.ToArray().All(v => v == 0)
                ? new BiquadAnalysis(FilterType.Empty, null, null, 0.0, 0, 0, true)
                : Biquad.Analyse(k, fs);
            o.Add(new FilterRecord(n, off, (s[off], s[off + 1]), k, PoolName(s[off + 1]), outs[n], Eeprom(off), an));
        }
        return o;
    }

    /// <summary>Biquads without source byte: 6 in the sum path (X:$B2..), 1 in the bass branch (X:$D1).</summary>
    public static List<FilterRecord> DecodeTailFilters(CodingData cd, double fs = Biquad.FsDefault)
    {
        var s = Stream(cd);
        if (s == null) return [];
        var o = new List<FilterRecord>();
        for (int i = 0; i < TailFilterOffsets.Length; i++)
        {
            int off = TailFilterOffsets[i];
            var k = ReadCoeffs(s, off);
            o.Add(new FilterRecord(NRec + i, off, null, k, i < 6 ? "sum" : "rx6", [], Eeprom(off),
                                   Biquad.Analyse(k, fs), TailRoles[i]));
        }
        return o;
    }

    /// <summary>Bass branch X:$D0..: input level (Q0.23) and target outputs.</summary>
    public static (double Gain, (int, int) Targets)? BassPath(CodingData cd)
    {
        var s = Stream(cd);
        if (s == null) return null;
        return (S24.Q23(s, BassGainOffset), (s[BassTargetOffset], s[BassTargetOffset + 1]));
    }

    public static List<int> ChannelLevels(CodingData cd)
    {
        var s = Stream(cd);
        if (s == null) return [];
        return Enumerable.Range(0, 12).Select(i => (s[LevelBase + 2 * i] << 8) | s[LevelBase + 2 * i + 1]).ToList();
    }

    /// <summary>DAC volume from 73:00: attenuation in milli-dB (0 = loudest, 60000 = mute),
    /// sent by the MCU to AD1836 (0..5) and AD1833 (6..11), register k%6+2.</summary>
    public static List<DacLevel> DacLevels(CodingData cd)
    {
        var o = new List<DacLevel>();
        var lv = ChannelLevels(cd);
        for (int k = 0; k < lv.Count; k++)
        {
            int v = lv[k];
            int signed = (v & 0x8000) != 0 ? v - 0x10000 : v;
            o.Add(new DacLevel(k, k < 6 ? "AD1836" : "AD1833", k % 6 + 2, v, signed / 1000.0,
                               Math.Min(DacMaxDb, (int)(signed / 1000.0))));
        }
        return o;
    }

    public static void SetDacAttenuation(CodingData cd, int k, double db)
    {
        if (k < 0 || k > 11) throw new ArgumentException("Channel 0..11 expected.");
        if (db != Math.Floor(db) || db < 0 || db > DacMaxDb)
            throw new ArgumentException($"Attenuation must be an integer between 0 and {DacMaxDb} dB.");
        int v = (int)db * 1000;
        Poke(cd, LevelBase + 2 * k, [(byte)(v >> 8), (byte)v]);
    }

    public static int[] DacMdb(byte[] s) => Enumerable.Range(0, 12).Select(k => (s[LevelBase + 2 * k] << 8) | s[LevelBase + 2 * k + 1]).ToArray();

    // ---------------------------------------------------------- signal graph --

    /// <summary>(routing 1, routing 2, record source bytes) or null.</summary>
    public static (byte[] Map1, byte[] Map2, byte[] Slots)? Routing(CodingData cd)
    {
        var s = Stream(cd);
        if (s == null) return null;
        return (s[..12], s[12..24], Enumerable.Range(0, NRec).Select(n => s[HeaderLen + n * RecLen + 1]).ToArray());
    }

    /// <summary>Path of every output from routing 2 back through the records. A record that reads a
    /// record with an equal or higher number gets its value of the previous frame (lag).</summary>
    public static IReadOnlyList<OutputPath> SignalGraph(CodingData cd)
    {
        Refresh(cd);
        if (cd.CachedGraph != null) return cd.CachedGraph;
        var r = Routing(cd);
        if (r is not var (map1, map2, slots)) return [];
        var o = new List<OutputPath>();
        for (int k = 0; k < map2.Length; k++)
        {
            int p = map2[k];
            var chain = new List<int>();
            var lag = new List<int>();
            var seen = new HashSet<int>();
            while (p >= 12 && p < 52 && seen.Add(p))
            {
                int n = p - 12;
                chain.Add(n);
                if (slots[n] >= 12 && slots[n] < 52 && slots[n] - 12 >= n) lag.Add(n);
                p = slots[n];
            }
            PathSource src = p >= 12 && p < 52 ? new(SourceKind.Loop, p, -1)
                : p < 12 ? new(SourceKind.Channel, p, map1[p]) : new(SourceKind.Direct, p, p);
            chain.Reverse();
            o.Add(new OutputPath(k, OutputTx[k].Line, OutputTx[k].Slot, src, chain, lag));
        }
        cd.CachedGraph = o;
        return o;
    }

    /// <summary>Record → outputs on whose path it lies (empty = no effect).</summary>
    public static List<int>[] RecordOutputs(CodingData cd)
    {
        var res = Enumerable.Range(0, NRec).Select(_ => new List<int>()).ToArray();
        foreach (var o in SignalGraph(cd))
            foreach (int n in o.Chain) res[n].Add(o.Output);
        return res;
    }

    /// <summary>Coefficients of all members up to output k, including the sum path chain.</summary>
    public static List<Coeffs> OutputChainCoeffs(CodingData cd, int k)
    {
        var o = SignalGraph(cd)[k];
        var chain = o.Chain.Select(n => FilterCoeffs(cd, n)).ToList();
        if (o.Source.Text.Contains("sum"))
            chain = Enumerable.Range(0, 6).Select(i => FilterCoeffs(cd, NRec + i)).Concat(chain).ToList();
        return chain;
    }

    public static bool RoutingChanged(CodingData cd, CodingData baseline)
    {
        var a = Routing(cd);
        var b = Routing(baseline);
        if (a is not var (a1, a2, a3) || b is not var (b1, b2, b3)) return false;
        return !(a1.SequenceEqual(b1) && a2.SequenceEqual(b2) && a3.SequenceEqual(b3));
    }

    // --------------------------------------------------------- coefficient edits --

    /// <summary>Writes 5 coefficients; source, routing and tag stay. Returns the quantised values.</summary>
    public static Coeffs SetFilterCoefficients(CodingData cd, int n, Coeffs coeffs)
    {
        var (raw, q) = Biquad.Quantize(coeffs);
        Poke(cd, CoeffOffset(n), Biquad.ToQ21Bytes(raw));
        return q;
    }

    public static Coeffs BypassRecord(CodingData cd, int n) => SetFilterCoefficients(cd, n, Coeffs.Unity);

    public static void RestoreFilter(CodingData cd, CodingData baseline, int n)
    {
        int off = CoeffOffset(n);
        Poke(cd, off, Peek(baseline, off, 15));
    }

    /// <summary>Scales the numerator only; the denominator stays, total underflow is refused, and the
    /// quantisation error must stay within 1 % of the requested gain.</summary>
    public static void SetFilterAttenuation(CodingData cd, int n, double db = -20.0, CodingData? baseline = null)
    {
        if (n < 0 || n >= NRec) throw new ArgumentException("Only main records 0..39 are editable.");
        if (!double.IsFinite(db) || db > 0) throw new ArgumentException("Attenuation must be finite and <= 0 dB.");
        int off = RecordCoeffOffset(n);
        var raw = Peek(baseline ?? cd, off, 15);
        double scale = Math.Pow(10, db / 20);
        int sign = baseline != null && RecordFlipped(cd, baseline, n) ? -1 : 1;
        var values = Enumerable.Range(0, 3).Select(j => sign * (int)Biquad.RoundEven(S24.Read(raw, 3 * j) * scale)).ToArray();
        if (values.All(v => v == 0)) throw new ArgumentException("Quantisation makes the numerator zero; attenuate less.");
        var data = Biquad.ToQ21Bytes(values).Concat(raw[9..]).ToArray();
        var original = ReadCoeffs(raw, 0);
        var candidate = ReadCoeffs(data, 0);
        double error = Biquad.MaxTransferError(original, candidate, sign * scale);
        if (error > .01 * scale)
            throw new ArgumentException($"Quantisation distorts the filter: maximum absolute transfer deviation " +
                $"{error:G6} > {0.01 * scale:G6}. Attenuate less; test not created.");
        Poke(cd, off, data);
    }

    /// <summary>Attenuates output k at the first suitable biquad of its chain. Returns the record.</summary>
    public static int AttenuateOutput(CodingData cd, int k, double db = -20.0, CodingData? baseline = null)
    {
        var refd = baseline ?? cd;
        var graph = SignalGraph(refd);
        if (k < 0 || k >= graph.Count) throw new ArgumentException($"Output must be between 0 and {NOut - 1}.");
        var chain = graph[k].Chain;
        if (chain.Count == 0)
            throw new ArgumentException($"Output {k} has no biquad in its path (source {graph[k].Source.Text}).");
        var rows = DecodeFilters(refd);
        Exception? last = null;
        foreach (int n in chain)
        {
            if (rows[n].Type == FilterType.Empty) continue;
            try { SetFilterAttenuation(cd, n, db, baseline); return n; }
            catch (ArgumentException e) { last = e; }
        }
        throw new ArgumentException($"No record of output {k} can be attenuated: {last?.Message}");
    }

    // ---------------------------------------------------------------- polarity --
    // A negated numerator of a chain member turns the sign of the output: magnitude, denominator
    // and stability stay, the phase jumps by 180 degrees. Detectable only relative to a baseline.

    static (int[] Num, byte[] Den) Numerator(CodingData cd, int n)
    {
        var raw = Peek(cd, RecordCoeffOffset(n), 15);
        return (Enumerable.Range(0, 3).Select(j => S24.Read(raw, 3 * j)).ToArray(), raw[9..]);
    }

    /// <summary>True if record n's numerator is a negative multiple of the baseline numerator.</summary>
    public static bool RecordFlipped(CodingData cd, CodingData baseline, int n)
    {
        var (b, den) = Numerator(cd, n);
        var (a, den0) = Numerator(baseline, n);
        long dot = 0;
        for (int i = 0; i < 3; i++) dot += (long)a[i] * b[i];
        return den.SequenceEqual(den0) && dot < 0;
    }

    public static bool OutputInverted(CodingData cd, CodingData baseline, int k)
        => SignalGraph(baseline)[k].Chain.Count(n => RecordFlipped(cd, baseline, n)) % 2 == 1;

    static void NegateNumerator(CodingData cd, int n)
    {
        var (vals, den) = Numerator(cd, n);
        if (vals.Contains(-0x800000))
            throw new ArgumentException($"Record {n}: numerator contains -4.0, not negatable in Q3.21.");
        Poke(cd, RecordCoeffOffset(n), Biquad.ToQ21Bytes(vals.Select(v => -v)).Concat(den).ToArray());
    }

    /// <summary>Sets output k inverted or normal relative to the baseline. Undoes an existing flip first,
    /// otherwise negates the last eligible record that lies only on output k. Returns the record, or
    /// null if nothing had to change.</summary>
    public static int? InvertOutput(CodingData cd, int k, CodingData? baseline = null, bool inverted = true)
    {
        var refd = baseline ?? cd;
        var graph = SignalGraph(refd);
        if (k < 0 || k >= graph.Count) throw new ArgumentException($"Output must be between 0 and {NOut - 1}.");
        if (baseline != null && OutputInverted(cd, refd, k) == inverted) return null;
        if (baseline == null && !inverted) return null;
        var chain = graph[k].Chain;
        if (chain.Count == 0)
            throw new ArgumentException($"Output {k} has no biquad in its path (source {graph[k].Source.Text}); nothing to invert.");
        if (baseline != null)
            foreach (int n in chain)
                if (RecordFlipped(cd, refd, n)) { NegateNumerator(cd, n); return n; }
        var owners = RecordOutputs(refd);
        Exception? last = null;
        foreach (int n in chain.Reverse())
        {
            var (vals, _) = Numerator(cd, n);
            if (!(owners[n].Count == 1 && owners[n][0] == k) || vals.All(v => v == 0)) continue;
            try { NegateNumerator(cd, n); return n; }
            catch (ArgumentException e) { last = e; }
        }
        throw new ArgumentException($"Output {k}: no record that lies only on this output can be negated" +
                                    (last != null ? $" ({last.Message})" : "") + ".");
    }

    // ----------------------------------------------------------------- routing --
    // Record n reads exactly one pool index (second tag byte); its result is pool 12+n. Routing 2
    // (bank byte 12+k) picks the pool index of output k. A loop (record reading itself through the
    // chain) is feedback and is refused.

    static void CheckPool(int p)
    {
        if (!IsValidPool(p)) throw new ArgumentException($"Pool index {p} invalid (0..57 or 58 = null).");
    }

    /// <summary>Records read backwards from pool index p (until an input or a loop).</summary>
    public static List<int> SourceChain(byte[] slots, int p)
    {
        var o = new List<int>();
        var seen = new HashSet<int>();
        while (p >= 12 && p < 52 && seen.Add(p - 12))
        {
            o.Add(p - 12);
            p = slots[p - 12];
        }
        return o;
    }

    public static List<List<int>> RoutingCycles(CodingData cd)
    {
        var r = Routing(cd);
        if (r is not var (_, _, slots)) return [];
        var found = new List<List<int>>();
        var done = new HashSet<int>();
        for (int n = 0; n < NRec; n++)
        {
            var path = new List<int>();
            int p = 12 + n;
            while (p >= 12 && p < 52 && !done.Contains(p - 12))
            {
                int m = p - 12;
                int idx = path.IndexOf(m);
                if (idx >= 0)
                {
                    var cyc = path.Skip(idx).ToList();
                    if (!found.Any(c => c.ToHashSet().SetEquals(cyc))) found.Add(cyc);
                    break;
                }
                path.Add(m);
                p = slots[m];
            }
            done.UnionWith(path);
        }
        return found;
    }

    public static void SetRecordSource(CodingData cd, int n, int p)
    {
        if (n < 0 || n >= NRec) throw new ArgumentException($"Record 0..{NRec - 1} expected.");
        CheckPool(p);
        var slots = Routing(cd)!.Value.Slots;
        if (SourceChain(slots, p).Contains(n))
            throw new ArgumentException($"bq{n} would read itself via {PoolName(p)} (loop).");
        Poke(cd, RecordSourceOffset(n), [(byte)p]);
    }

    public static void SetOutputSource(CodingData cd, int k, int p)
    {
        if (k < 0 || k >= NOut) throw new ArgumentException($"Output 0..{NOut - 1} expected.");
        CheckPool(p);
        Poke(cd, Route2Base + k, [(byte)p]);
    }

    /// <summary>(records, outputs) that read the result of record n directly.</summary>
    public static (List<int> Records, List<int> Outputs) RecordReaders(CodingData cd, int n)
    {
        var (_, map2, slots) = Routing(cd)!.Value;
        int p = 12 + n;
        return (Enumerable.Range(0, NRec).Where(m => slots[m] == p && m != n).ToList(),
                Enumerable.Range(0, NOut).Where(k => map2[k] == p).ToList());
    }

    /// <summary>Takes record n out of all chains: its readers read its source; n then reads null.</summary>
    public static (List<int> Records, List<int> Outputs) UnhookRecord(CodingData cd, int n)
    {
        int src = Routing(cd)!.Value.Slots[n];
        var (recs, outs) = RecordReaders(cd, n);
        foreach (int m in recs) Poke(cd, RecordSourceOffset(m), [(byte)src]);
        foreach (int k in outs) SetOutputSource(cd, k, src);
        Poke(cd, RecordSourceOffset(n), [(byte)PoolZero]);
        return (recs, outs);
    }

    /// <summary>Appends record n to the end of the chain of output k.</summary>
    public static void AppendRecord(CodingData cd, int k, int n)
    {
        var map2 = Routing(cd)!.Value.Map2;
        SetRecordSource(cd, n, map2[k]);
        SetOutputSource(cd, k, 12 + n);
    }

    /// <summary>Records on no output path that no other record reads.</summary>
    public static List<int> FreeRecords(CodingData cd)
    {
        var outs = RecordOutputs(cd);
        return Enumerable.Range(0, NRec).Where(n =>
        {
            if (outs[n].Count > 0) return false;
            var (r, o) = RecordReaders(cd, n);
            return r.Count == 0 && o.Count == 0;
        }).ToList();
    }

    public static RoutingReport? RoutingReport(CodingData cd)
    {
        var r = Routing(cd);
        if (r is not var (_, _, slots)) return null;
        var lag = Enumerable.Range(0, NRec).Where(n => slots[n] >= 12 && slots[n] < 52 && slots[n] - 12 >= n).ToList();
        var silent = SignalGraph(cd).Where(o => o.Source.IsNull || o.Source.Kind == SourceKind.Loop).Select(o => o.Output).ToList();
        return new RoutingReport(RoutingCycles(cd), lag, FreeRecords(cd), silent);
    }

    // ------------------------------------------------------------ channel test --
    // Mute = numerator b0..b2 of a chain member exactly 0; denominator, source and routing stay.

    public static List<int> ActiveOutputs(CodingData cd)
        => SignalGraph(cd).Where(o => !o.Source.IsNull).Select(o => o.Output).ToList();

    /// <summary>Chain member that belongs to this output only (or null).</summary>
    public static int? MuteRecordFor(CodingData cd, int k)
    {
        var outs = RecordOutputs(cd);
        foreach (int n in SignalGraph(cd)[k].Chain)
            if (outs[n].Count == 1 && outs[n][0] == k) return n;
        return null;
    }

    public static int? MuteOutput(CodingData cd, int k)
    {
        if (SignalGraph(cd)[k].Source.IsNull) return null;
        int n = MuteRecordFor(cd, k) ?? throw new ArgumentException(
            $"Output {k} has no record of its own; muting without a routing change is not possible.");
        Poke(cd, RecordCoeffOffset(n), new byte[9]);
        return n;
    }

    public static bool IsOutputMuted(CodingData cd, int k)
        => MuteRecordFor(cd, k) is int n && Peek(cd, RecordCoeffOffset(n), 9).All(b => b == 0);

    public static int? UnmuteOutput(CodingData cd, CodingData baseline, int k)
    {
        var n = MuteRecordFor(cd, k);
        if (n != null) RestoreFilter(cd, baseline, n.Value);
        return n;
    }

    /// <summary>Copy in which only the outputs in active play; CRC fixed.</summary>
    public static CodingData MakeTestBank(CodingData cd, IReadOnlyCollection<int> active)
    {
        var o = cd.Clone();
        foreach (int k in ActiveOutputs(cd))
            if (!active.Contains(k)) MuteOutput(o, k);
        FixCrc(o);
        if (RoutingChanged(o, cd)) throw new InvalidOperationException("Internal error: routing changed.");
        return o;
    }

    public static readonly string[] TestModes = ["solo", "binaer", "quelle"];

    public static List<TestStep> TestPlan(CodingData cd, string mode = "solo")
    {
        var act = ActiveOutputs(cd);
        switch (mode)
        {
            case "solo":
                return act.Select(k => new TestStep($"solo_{k:00}", [k], $"output {k} only")).ToList();
            case "binaer":
                int bits = Math.Max(1, (int)Math.Ceiling(Math.Log2(act.Count + 1)));
                var code = act.Select((k, i) => (k, i + 1)).ToDictionary(x => x.k, x => x.Item2);
                return Enumerable.Range(0, bits).Select(b => new TestStep($"bit_{b}",
                    act.Where(k => ((code[k] >> b) & 1) == 1).ToList(), $"bit {b} of the output code")).ToList();
            case "quelle":
                var groups = new List<(string Src, List<int> Outs)>();
                foreach (var o in SignalGraph(cd))
                {
                    if (!act.Contains(o.Output)) continue;
                    string s = o.Source.RootName;
                    var g = groups.FindIndex(x => x.Src == s);
                    if (g < 0) groups.Add((s, [o.Output])); else groups[g].Outs.Add(o.Output);
                }
                return groups.Select(g => new TestStep($"quelle_{g.Src}", g.Outs, $"signals from {g.Src} only")).ToList();
        }
        throw new ArgumentException($"Test mode must be one of {string.Join(", ", TestModes)}.");
    }

    public static Dictionary<int, int> BinaryCodes(CodingData cd)
        => ActiveOutputs(cd).Select((k, i) => (k, i + 1)).ToDictionary(x => x.k, x => x.Item2);

    // ------------------------------------------------------------- roles, flags --

    /// <param name="skipMuted">Ignore all-zero (mute) stages: the band the output plays when unmuted.</param>
    public static (double Lo, double Hi, double Peak) OutputBand(CodingData cd, int k, double fs = Biquad.FsDefault, bool skipMuted = false)
    {
        var freqs = Biquad.LogFreqs(240, 10.0, 23000.0).Where(f => f < fs / 2).ToArray();
        var chain = OutputChainCoeffs(cd, k).Where(c => !skipMuted || c.B0 != 0 || c.B1 != 0 || c.B2 != 0).ToList();
        var db = Biquad.ChainResponseDb(chain, freqs, fs);
        double peak = db.Max();
        var band = freqs.Where((f, i) => db[i] >= peak - 6).ToArray();
        return (band[0], band[^1], peak);
    }

    public static string ClassifyBand(double lo, double hi, double nyquistOpen = 15000.0)
    {
        if (hi <= 70) return "Subwoofer";
        if (lo < 25) return "Bass";
        if (hi <= 400) return "Tiefton";
        if (lo >= 2500) return "Hochton";
        if (hi >= nyquistOpen) return lo < 200 ? "Breitband" : "Mittel-/Hochton";
        if (lo < 150 && hi < 3000) return "Tief-/Mittelton";
        return "Mittelton";
    }

    /// <summary>Role per output from the pass band (6 dB below the maximum) of its chain.
    /// An interpretation of the coding, not a measurement.</summary>
    public static List<OutputRole> OutputRoles(CodingData cd, double fs = Biquad.FsDefault)
    {
        var o = new List<OutputRole>();
        foreach (var p in SignalGraph(cd))
        {
            int k = p.Output;
            string root = p.Source.RootName;
            if (p.Source.IsNull) { o.Add(new OutputRole(k, "stumm", null, root, k ^ 1)); continue; }
            var (lo, hi, peak) = OutputBand(cd, k, fs);
            o.Add(new OutputRole(k, peak < -100 ? "stumm" : ClassifyBand(lo, hi), (lo, hi), root, k ^ 1));
        }
        return o;
    }

    /// <summary>Channel flags from bank offset 728 (MCU volume calculation): bit 3/2 side A/B,
    /// bit 1/0 front/rear, bits 6..4 group 1..4. Evidence: patterns of the reference banks.</summary>
    public static List<ChannelFlag> ChannelFlags(CodingData cd)
    {
        var s = Stream(cd);
        if (s == null) return [];
        return Enumerable.Range(0, NOut).Select(k =>
        {
            byte v = s[FlagsOffset + k];
            return new ChannelFlag(k, v, (v & 8) != 0 ? "A" : (v & 4) != 0 ? "B" : "",
                                   (v & 2) != 0 ? "vorn" : (v & 1) != 0 ? "hinten" : "", (v >> 4) & 7);
        }).ToList();
    }

    // -------------------------------------------------------------- level pairs --

    public static int LevelPairOffset(int p) => LevelBase + p * 4;

    public static (int Left, int Right) GetLevelPair(CodingData cd, int p)
    {
        var d = Peek(cd, LevelPairOffset(p), 4);
        return ((d[0] << 8) | d[1], (d[2] << 8) | d[3]);
    }

    public static void SetLevelPair(CodingData cd, int p, int? left = null, int? right = null)
    {
        var cur = Peek(cd, LevelPairOffset(p), 4);
        if (left is int l) { cur[0] = (byte)(l >> 8); cur[1] = (byte)l; }
        if (right is int r) { cur[2] = (byte)(r >> 8); cur[3] = (byte)r; }
        Poke(cd, LevelPairOffset(p), cur);
    }

    public static void RestoreLevelPair(CodingData cd, CodingData baseline, int p)
        => Poke(cd, LevelPairOffset(p), Peek(baseline, LevelPairOffset(p), 4));

    public static List<int> DiffRecords(CodingData cd, CodingData baseline)
        => Enumerable.Range(0, NRec + TailFilterOffsets.Length)
                     .Where(n => !Peek(cd, CoeffOffset(n), 15).AsSpan().SequenceEqual(Peek(baseline, CoeffOffset(n), 15)))
                     .ToList();

    public static List<int> DiffPairs(CodingData cd, CodingData baseline)
        => Enumerable.Range(0, NPairs).Where(p => GetLevelPair(cd, p) != GetLevelPair(baseline, p)).ToList();

    public static string DescribePair(CodingData cd, int p)
    {
        var lv = DacLevels(cd).Skip(2 * p).Take(2).ToList();
        return $"{lv[0].Chip}: " + string.Join(" / ", lv.Select(c => c.Db != 0 ? $"-{c.Db} dB" : "0 dB"));
    }

    // ----------------------------------------------------- responses with delay --

    /// <summary>Pure delay up to output k in samples: frame lag plus rear delay.</summary>
    public static int OutputExtraSamples(CodingData cd, int k, double fs = Biquad.FsDefault, bool rearDelay = true)
    {
        int extra = SignalGraph(cd)[k].Lag.Count;
        if (rearDelay && Timing.RearDelay(cd, fs) is { } hd && hd.Outputs.Contains(k)) extra += hd.Samples;
        return extra;
    }

    public static Complex OutputResponse(CodingData cd, int k, double f, double fs = Biquad.FsDefault, bool rearDelay = true)
    {
        var h = Biquad.ChainResponse(OutputChainCoeffs(cd, k), f, fs);
        return h * Complex.Exp(new Complex(0, -2 * Math.PI * f * OutputExtraSamples(cd, k, fs, rearDelay) / fs));
    }

    /// <summary>Phase up to output k in degrees (-180..180); with reference: k minus ref.</summary>
    public static double[] OutputPhaseDeg(CodingData cd, int k, IReadOnlyList<double> freqs, double fs = Biquad.FsDefault,
                                          bool rearDelay = true, int? reference = null)
    {
        var o = new double[freqs.Count];
        for (int i = 0; i < freqs.Count; i++)
        {
            var h = OutputResponse(cd, k, freqs[i], fs, rearDelay);
            if (reference is int r)
            {
                var rr = OutputResponse(cd, r, freqs[i], fs, rearDelay);
                h = rr != Complex.Zero ? h / rr : new Complex(double.NaN, double.NaN);
            }
            o[i] = double.IsFinite(h.Real) && double.IsFinite(h.Imaginary) && h != Complex.Zero
                ? h.Phase * 180 / Math.PI : double.NaN;
        }
        return o;
    }

    static double FloorMod(double a, double m) => a - m * Math.Floor(a / m);

    /// <summary>Group delay up to output k in ms: chain incl. sum path, frame lag, optional rear delay.</summary>
    public static double[] OutputGroupDelayMs(CodingData cd, int k, IReadOnlyList<double> freqs, double fs = Biquad.FsDefault,
                                              bool rearDelay = true)
    {
        var chain = OutputChainCoeffs(cd, k);
        int extra = OutputExtraSamples(cd, k, fs, rearDelay);
        double Phase(double f)
        {
            var h = Biquad.ChainResponse(chain, f, fs);
            return Math.Atan2(h.Imaginary, h.Real);
        }
        var o = new double[freqs.Count];
        for (int i = 0; i < freqs.Count; i++)
        {
            double f = freqs[i], df = f * 1e-3;
            double dp = FloorMod(Phase(f + df) - Phase(f - df) + Math.PI, 2 * Math.PI) - Math.PI;
            o[i] = -dp / (2 * Math.PI * 2 * df) * 1000 + extra * 1000 / fs;
        }
        return o;
    }
}
