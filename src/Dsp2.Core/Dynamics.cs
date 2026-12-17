namespace Dsp2.Core;

/// <summary>Manufacturer data outside the BMW coding file (research report LIMITER_GAE_2026-12-04 (not published)):
/// GAL thresholds and GAE map (blocks 06-0F internal, 7E-B6 external), the speed compressor of DSP 1
/// (block 42), the bass/treble distribution (blocks 43/44) and the subwoofer limiter of DSP 2
/// (filter bank bytes 740-754). The MCU recomputes the area CRCs of both EEPROMs after a diagnostic
/// block write; the filter bank CRC is kept by <see cref="Bank"/>.</summary>
public static class Dynamics
{
    public const int GalBytes = 90, MapBytes = 200, MapRows = 20, MapCols = 10, Bands = 7;
    public const double MaxGaeDb = 20.0;

    /// <summary>Start and length of the GAL rows in the 90-byte part (3E:4179 / 3E:4173).</summary>
    public static readonly int[] GalRowStart = [0, 10, 22, 35, 50, 70], GalRowLen = [10, 12, 13, 15, 20, 20];

    /// <summary>External addresses of the three table sets (3E:4165 / 3E:416B).</summary>
    static readonly (int Gal, int Map)[] SpiSets = [(0x3E6, 0x446), (0x516, 0x576), (0x646, 0x6A6)];
    /// <summary>Fallback set 0 in the internal EEPROM (file offsets = CPU − $3000).</summary>
    const int IntGal = 0x0BE, IntMap = 0x11B, IntFirstBlock = 0x06, IntBlockStart = 0x0BE, IntBlockLen = 31;
    static readonly int[] SpiAreaStart = [0x000, 0x052, 0x074, 0x3E6, 0x798, 0x7DA];

    // ------------------------------------------------------------- locations --

    /// <summary>Diagnostic block and byte of an external (SPI) address (38:9B98 inverse).</summary>
    public static (int Block, int Index) SpiToBlock(int addr)
    {
        int area = Array.FindLastIndex(SpiAreaStart, s => s <= addr);
        int logical = addr - 2 * area;
        return (0x40 + logical / 16, logical % 16);
    }

    static (int Block, int Index) IntToBlock(int file)
    {
        int off = file - IntBlockStart;
        return (IntFirstBlock + off / IntBlockLen, off % IntBlockLen);
    }

    static (int, int) Loc(int set, int start, int i) => set == 0 ? IntToBlock(start + i) : SpiToBlock(start + i);

    static int Start(int set, bool map)
    {
        if (set is < 0 or > 3) throw new ArgumentException("Table set 0..3 expected.");
        return set == 0 ? (map ? IntMap : IntGal) : (map ? SpiSets[set - 1].Map : SpiSets[set - 1].Gal);
    }

    static byte[]? ReadRun(CodingData cd, int set, bool map, int n)
    {
        int s = Start(set, map);
        var o = new byte[n];
        for (int i = 0; i < n; i++)
        {
            var (b, k) = Loc(set, s, i);
            var d = cd.Get(b);
            if (d == null || k >= d.Length) return null;
            o[i] = d[k];
        }
        return o;
    }

    static void WriteRun(CodingData cd, int set, bool map, byte[] data)
    {
        int s = Start(set, map);
        var buf = new Dictionary<int, byte[]>();
        for (int i = 0; i < data.Length; i++)
        {
            var (b, k) = Loc(set, s, i);
            if (!buf.TryGetValue(b, out var arr))
            {
                var d = cd.Get(b) ?? throw new ArgumentException($"Block {b:X2} is not in the loaded data.");
                buf[b] = arr = (byte[])d.Clone();
            }
            arr[k] = data[i];
        }
        foreach (var (b, arr) in buf) cd.Set(b, arr);
    }

    /// <summary>Blocks touched by a table set (for display).</summary>
    public static string SetBlocks(int set)
    {
        var a = Loc(set, Start(set, false), 0);
        var z = Loc(set, Start(set, true), MapBytes - 1);
        return $"{a.Item1:X2}:{a.Item2:X2}–{z.Item1:X2}:{z.Item2:X2}";
    }

    // ------------------------------------------------------------------ GAE --

    /// <summary>Selected table set (GAE_TABELLE, 45:0D); 0 or invalid → internal fallback.</summary>
    public static int SelectedSet(CodingData cd)
    {
        var b = cd.Get(0x45);
        if (b == null || b.Length <= 0x0D) return 0;
        return b[0x0D] is >= 1 and <= 3 ? b[0x0D] : 0;
    }

    public static byte[]? ReadGal(CodingData cd, int set) => ReadRun(cd, set, false, GalBytes);
    public static byte[]? ReadMap(CodingData cd, int set) => ReadRun(cd, set, true, MapBytes);
    public static void WriteGal(CodingData cd, int set, byte[] gal) => WriteRun(cd, set, false, Check(gal, GalBytes));
    public static void WriteMap(CodingData cd, int set, byte[] map) => WriteRun(cd, set, true, Check(map, MapBytes));

    static byte[] Check(byte[] d, int n) => d.Length == n ? d : throw new ArgumentException($"{n} bytes expected.");

    /// <summary>GAL row (thresholds) of step 1..6.</summary>
    public static int[] GalRow(byte[] gal, int step) =>
        gal.Skip(GalRowStart[step - 1]).Take(GalRowLen[step - 1]).Select(x => (int)x).ToArray();

    /// <summary>Map byte → boost in dB (39:A6B7: hundreds = exponent e, rest m, value m·10^e,
    /// |20·log10(value/100)|, at most 20 dB).</summary>
    public static double DecodeDb(byte v)
    {
        int e = 0, m = v;
        while (m > 100) { m -= 100; e++; }
        double val = m * Math.Pow(10, e);
        if (val <= 0) return MaxGaeDb;
        return Math.Min(Math.Abs(20 * Math.Log10(val / 100.0)), MaxGaeDb);
    }

    /// <summary>Boost in dB (0..20) → map byte (exponent 1: 110..199, 20 dB = 210).</summary>
    public static byte EncodeDb(double db)
    {
        db = Math.Clamp(db, 0, MaxGaeDb);
        int m = (int)Math.Round(Math.Pow(10, db / 20) * 10);
        return m >= 100 ? (byte)210 : (byte)(100 + Math.Max(m, 10));
    }

    /// <summary>Speed of map row r (km/h, hypothesis on the unit: bus value × 2).</summary>
    public static int RowSpeed(int r) => (r + 1) * 10;

    // ----------------------------------------------------------- compressor --

    /// <summary>Speed compressor of DSP 1 (block 42 bytes 3..12).</summary>
    public sealed record Compressor(int Threshold0, int Threshold, int Mask, int Attack, int Release)
    {
        public bool Off => Threshold0 > 250 && (Threshold > 250 || (Mask & 0x0F) == 0x0F);
    }

    public static Compressor? ReadCompressor(CodingData cd)
    {
        var b = cd.Get(0x42);
        if (b == null || b.Length < 13) return null;
        return new Compressor(b[3], b[4], b[5], S24.ReadU(b, 7), S24.ReadU(b, 10));
    }

    public static void WriteCompressor(CodingData cd, Compressor c)
    {
        var b = (byte[])(cd.Get(0x42) ?? throw new ArgumentException("Block 42 is not in the loaded data.")).Clone();
        b[3] = Byte(c.Threshold0); b[4] = Byte(c.Threshold); b[5] = Byte(c.Mask);
        S24.WriteU(b, 7, c.Attack); S24.WriteU(b, 10, c.Release);
        cd.Set(0x42, b);
    }

    static byte Byte(int v) => v is >= 0 and <= 255 ? (byte)v : throw new ArgumentException($"{v} is not a byte.");

    /// <summary>One-pole coefficient (Q23, old-value weight) → time constant in ms; 0 = instant.</summary>
    public static double CoeffToMs(int q, double fs = Biquad.FsDefault)
    {
        double c = q / 8388608.0;
        if (c <= 0) return 0;
        if (c >= 1) return double.PositiveInfinity;
        return -1000.0 / (fs * Math.Log(c));
    }

    public static int MsToCoeff(double ms, double fs = Biquad.FsDefault)
    {
        if (ms <= 0) return 0;
        double c = Math.Exp(-1000.0 / (fs * ms));
        return (int)Math.Clamp(Math.Round(c * 8388608.0), 0, 0x7FFFFF);
    }

    // --------------------------------------------------------- sub limiter --

    public const int LimiterOffset = 740;

    /// <summary>Summing path limiter of DSP 2 (X:$AD..$B1).</summary>
    public sealed record Limiter(int Release, int Attack, int Threshold, int Makeup, int Shift)
    {
        /// <summary>Limit level in dBFS of the summed bass signal (T/2).</summary>
        public double LimitDb => Threshold <= 0 ? double.NegativeInfinity : 20 * Math.Log10(Threshold / 8388608.0 / 2);
        public double MakeupDb => Makeup <= 0 ? double.NegativeInfinity : 20 * Math.Log10(Makeup / 8388608.0 * Math.Pow(2, Shift));
        public double CeilingDb => LimitDb + MakeupDb;
    }

    public static Limiter? ReadLimiter(CodingData cd)
    {
        if (Bank.Stream(cd) == null) return null;
        var r = Bank.Peek(cd, LimiterOffset, 15);
        return new Limiter(S24.ReadU(r, 0), S24.ReadU(r, 3), S24.ReadU(r, 6), S24.ReadU(r, 9), S24.ReadU(r, 12));
    }

    public static void WriteLimiter(CodingData cd, Limiter l)
    {
        if (l.Shift is < 0 or > 23) throw new ArgumentException("Shift 0..23 expected.");
        var r = new byte[15];
        S24.WriteU(r, 0, l.Release); S24.WriteU(r, 3, l.Attack); S24.WriteU(r, 6, l.Threshold);
        S24.WriteU(r, 9, l.Makeup); S24.WriteU(r, 12, l.Shift);
        Bank.Poke(cd, LimiterOffset, r);
    }

    /// <summary>Limiter with limit level and make-up gain in dB; the shift takes the whole-6-dB part.</summary>
    public static Limiter LimiterFromDb(Limiter cur, double limitDb, double makeupDb, double attackMs, double releaseMs, double fs = Biquad.FsDefault)
    {
        double t = 2 * Math.Pow(10, limitDb / 20);
        if (t <= 0 || t >= 1) throw new ArgumentException("Limit level must be below −6 dBFS.");
        double g = Math.Pow(10, makeupDb / 20);
        int shift = 0;
        while (g >= 1 && shift < 23) { g /= 2; shift++; }
        if (g >= 1) throw new ArgumentException("Make-up gain too high.");
        return cur with
        {
            Threshold = (int)Math.Round(t * 8388608.0), Makeup = (int)Math.Round(g * 8388608.0), Shift = shift,
            Attack = MsToCoeff(attackMs, fs), Release = MsToCoeff(releaseMs, fs),
        };
    }

    // -------------------------------------------------------- tone controls --

    /// <summary>Bass/treble distribution over the 7 EQ bands (percent) and corner frequencies (blocks 43/44).</summary>
    public sealed record ToneCurves(int BassHz, int[] Bass, int TrebleHz, int[] Treble);

    public static ToneCurves? ReadTone(CodingData cd)
    {
        var a = cd.Get(0x43); var b = cd.Get(0x44);
        if (a == null || b == null || a.Length < 16 || b.Length < 9) return null;
        return new ToneCurves((a[7] << 8) | a[8], a.Skip(9).Take(7).Select(x => (int)x).ToArray(),
                              (b[0] << 8) | b[1], b.Skip(2).Take(7).Select(x => (int)x).ToArray());
    }

    public static void WriteTone(CodingData cd, ToneCurves t)
    {
        if (t.Bass.Length != Bands || t.Treble.Length != Bands) throw new ArgumentException("7 values per curve expected.");
        var a = (byte[])(cd.Get(0x43) ?? throw new ArgumentException("Block 43 missing.")).Clone();
        var b = (byte[])(cd.Get(0x44) ?? throw new ArgumentException("Block 44 missing.")).Clone();
        if (t.BassHz is < 1 or > 0xFFFF || t.TrebleHz is < 1 or > 0xFFFF) throw new ArgumentException("Frequency 1..65535 Hz expected.");
        a[7] = (byte)(t.BassHz >> 8); a[8] = (byte)t.BassHz;
        b[0] = (byte)(t.TrebleHz >> 8); b[1] = (byte)t.TrebleHz;
        for (int i = 0; i < Bands; i++) { a[9 + i] = Byte(t.Bass[i]); b[2 + i] = Byte(t.Treble[i]); }
        cd.Set(0x43, a); cd.Set(0x44, b);
    }
}
