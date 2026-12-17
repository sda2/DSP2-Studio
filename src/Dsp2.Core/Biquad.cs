using System.Numerics;

namespace Dsp2.Core;

/// <summary>Filter types: detected from coefficients and/or used for design.</summary>
public enum FilterType
{
    Unknown, Empty, Identity, Constant, HighPass, HpLike, LowPass, PeakEq, BandPass,
    LowShelf, HighShelf, Notch, AllPass, PassThrough,
}

public static class FilterTypes
{
    /// <summary>English display name.</summary>
    public static string Display(this FilterType t) => t switch
    {
        FilterType.HighPass => "High-pass", FilterType.HpLike => "HP-like", FilterType.LowPass => "Low-pass",
        FilterType.PeakEq => "Peak/EQ", FilterType.BandPass => "Band-pass", FilterType.Identity => "Identity",
        FilterType.Constant => "Constant", FilterType.Empty => "empty", FilterType.Unknown => "unknown",
        FilterType.LowShelf => "Low-shelf", FilterType.HighShelf => "High-shelf", FilterType.Notch => "Notch",
        FilterType.AllPass => "All-pass", FilterType.PassThrough => "Pass-through", _ => t.ToString(),
    };

    /// <summary>Identifier used by the Python version (backups of the Studio, tests).</summary>
    public static string PyName(this FilterType t) => t switch
    {
        FilterType.HighPass => "Hochpass", FilterType.HpLike => "HP-artig", FilterType.LowPass => "Tiefpass",
        FilterType.PeakEq => "Peak/EQ", FilterType.BandPass => "Bandpass", FilterType.Identity => "Identitaet",
        FilterType.Constant => "Konstant", FilterType.Empty => "leer", FilterType.Unknown => "unbekannt",
        FilterType.LowShelf => "Low-Shelf", FilterType.HighShelf => "High-Shelf", FilterType.Notch => "Notch",
        FilterType.AllPass => "Allpass", FilterType.PassThrough => "Durchlass", _ => t.ToString(),
    };

    public static readonly FilterType[] DesignTypes =
    [
        FilterType.PeakEq, FilterType.LowPass, FilterType.HighPass, FilterType.LowShelf, FilterType.HighShelf,
        FilterType.BandPass, FilterType.Notch, FilterType.AllPass, FilterType.PassThrough,
    ];
}

/// <summary>Coefficients b0 b1 b2 a1 a2 (a0 = 1): y = b0 x + b1 x1 + b2 x2 - a1 y1 - a2 y2.</summary>
public readonly record struct Coeffs(double B0, double B1, double B2, double A1, double A2)
{
    public double[] ToArray() => [B0, B1, B2, A1, A2];
    public static Coeffs From(IReadOnlyList<double> v) => new(v[0], v[1], v[2], v[3], v[4]);
    public static readonly Coeffs Unity = new(1, 0, 0, 0, 0);
}

public sealed record BiquadAnalysis(FilterType Type, double? F0, double? Q, double Gain,
                                    double Dc, double Ny, bool Stable, bool Inverted = false);

public static class Biquad
{
    public const double FsDefault = 44100.0;
    public const double Q21 = 2097152.0;               // 2^21
    public const double CoeffLimit = 4 - 1 / Q21;      // largest value in Q3.21

    public static double RoundEven(double v) => Math.Round(v, MidpointRounding.ToEven);

    public static BiquadAnalysis Analyse(Coeffs k, double fs = FsDefault)
    {
        if (!double.IsFinite(fs) || fs <= 0)
            throw new ArgumentException("Sample rate must be positive and finite.");
        var (b0, b1, b2, a1, a2) = (k.B0, k.B1, k.B2, k.A1, k.A2);
        bool stable = Math.Abs(a2) < 1.0 && Math.Abs(a1) < 1 + a2;
        double d1 = 1 + a1 + a2, d2 = 1 - a1 + a2;
        double dc = Math.Abs(d1) > 1e-12 ? (b0 + b1 + b2) / d1 : double.PositiveInfinity;
        double ny = Math.Abs(d2) > 1e-12 ? (b0 - b1 + b2) / d2 : double.PositiveInfinity;

        var typ = FilterType.Unknown;
        if (Math.Abs(dc) < 0.02 && Math.Abs(ny - 1) < 0.03) typ = FilterType.HighPass;
        else if (Math.Abs(ny) < 0.02 && Math.Abs(dc - 1) < 0.03) typ = FilterType.LowPass;
        else if (Math.Abs(dc - 1) < 0.03 && Math.Abs(ny - 1) < 0.03) typ = FilterType.PeakEq;
        else if (Math.Abs(dc) < 0.02 && Math.Abs(ny) < 0.02) typ = FilterType.BandPass;

        double? f0 = null, q = null;
        // inverse BLT including real poles; Q is the pole/prototype Q
        if (stable && d1 > 0 && d2 > 0)
        {
            f0 = fs / Math.PI * Math.Atan(Math.Sqrt(d1 / d2));
            q = Math.Sqrt(d1 * d2) / (2 * (1 - a2));
        }
        if (b0 == 1.0 && b1 == a1 && b2 == a2) { typ = FilterType.Identity; f0 = null; q = null; }
        else if (a1 == 0 && a2 == 0 && b1 == 0 && b2 == 0) { typ = FilterType.Constant; f0 = null; q = null; }
        else if (Math.Abs(b0 - b2) <= 1 / Q21 && Math.Abs(b1 + 2 * b0) <= 2 / Q21 && Math.Abs(ny - 1) < .03)
            typ = Math.Abs(dc) < .02 ? FilterType.HighPass : FilterType.HpLike;

        double gain = 0.0;
        if (typ == FilterType.PeakEq && f0 is double f && f != 0)
        {
            double w = 2 * Math.PI * f / fs;
            var z = new Complex(Math.Cos(w), Math.Sin(w));
            var h = (b0 + b1 / z + b2 / (z * z)) / (1 + a1 / z + a2 / (z * z));
            gain = h.Magnitude > 0 ? 20 * Math.Log10(h.Magnitude) : double.NegativeInfinity;
        }
        if (typ == FilterType.Unknown && stable && (Math.Abs(dc + 1) < 0.03 || Math.Abs(ny + 1) < 0.03))
        {
            // polarity-inverted filter (Mixer.Invert negates b0..b2): classify the negated numerator
            var neg = Analyse(new Coeffs(-b0, -b1, -b2, a1, a2), fs);
            if (neg.Type != FilterType.Unknown)
                return neg with { Dc = dc, Ny = ny, Inverted = true };
        }
        return new BiquadAnalysis(typ, f0, q, gain, dc, ny, stable);
    }

    /// <summary>True if the biquad flips the polarity: an inverted standard filter or a negative constant.</summary>
    public static bool FlipsPolarity(BiquadAnalysis a, Coeffs k)
        => a.Inverted || (a.Type == FilterType.Constant && k.B0 < 0);

    /// <summary>RBJ "Audio EQ Cookbook" designs. Returns normalised coefficients (a0 = 1).</summary>
    public static Coeffs Design(FilterType typ, double f0 = 1000.0, double q = 0.7071, double gainDb = 0.0,
                                double fs = FsDefault)
    {
        if (typ == FilterType.PassThrough) return Coeffs.Unity;
        if (!FilterTypes.DesignTypes.Contains(typ))
            throw new ArgumentException($"Unknown filter type '{typ.PyName()}'.");
        foreach (var (name, v) in new[] { ("f0", f0), ("Q", q), ("Gain", gainDb), ("fs", fs) })
            if (!double.IsFinite(v)) throw new ArgumentException($"{name} must be finite.");
        if (!(0 < f0 && f0 < fs / 2))
            throw new ArgumentException($"f0 must be between 0 and {fs / 2:0.####} Hz.");
        if (q <= 0) throw new ArgumentException("Q must be positive.");
        double A = Math.Pow(10, gainDb / 40);
        double w = 2 * Math.PI * f0 / fs;
        double c = Math.Cos(w), al = Math.Sin(w) / (2 * q);
        double b0, b1, b2, a0, a1, a2;
        switch (typ)
        {
            case FilterType.PeakEq:
                (b0, b1, b2) = (1 + al * A, -2 * c, 1 - al * A); (a0, a1, a2) = (1 + al / A, -2 * c, 1 - al / A); break;
            case FilterType.LowPass:
                (b0, b1, b2) = ((1 - c) / 2, 1 - c, (1 - c) / 2); (a0, a1, a2) = (1 + al, -2 * c, 1 - al); break;
            case FilterType.HighPass:
                (b0, b1, b2) = ((1 + c) / 2, -(1 + c), (1 + c) / 2); (a0, a1, a2) = (1 + al, -2 * c, 1 - al); break;
            case FilterType.BandPass:
                (b0, b1, b2) = (al, 0.0, -al); (a0, a1, a2) = (1 + al, -2 * c, 1 - al); break;
            case FilterType.Notch:
                (b0, b1, b2) = (1.0, -2 * c, 1.0); (a0, a1, a2) = (1 + al, -2 * c, 1 - al); break;
            case FilterType.AllPass:
                (b0, b1, b2) = (1 - al, -2 * c, 1 + al); (a0, a1, a2) = (1 + al, -2 * c, 1 - al); break;
            default:
                double s = 2 * Math.Sqrt(A) * al;
                if (typ == FilterType.LowShelf)
                {
                    (b0, b1, b2) = (A * ((A + 1) - (A - 1) * c + s), 2 * A * ((A - 1) - (A + 1) * c), A * ((A + 1) - (A - 1) * c - s));
                    (a0, a1, a2) = ((A + 1) + (A - 1) * c + s, -2 * ((A - 1) + (A + 1) * c), (A + 1) + (A - 1) * c - s);
                }
                else
                {
                    (b0, b1, b2) = (A * ((A + 1) + (A - 1) * c + s), -2 * A * ((A - 1) + (A + 1) * c), A * ((A + 1) + (A - 1) * c - s));
                    (a0, a1, a2) = ((A + 1) - (A - 1) * c + s, 2 * ((A - 1) - (A + 1) * c), (A + 1) - (A - 1) * c - s);
                }
                break;
        }
        return new Coeffs(b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);
    }

    public static Complex Response(Coeffs k, double f, double fs = FsDefault)
    {
        var z = new Complex(Math.Cos(2 * Math.PI * f / fs), -Math.Sin(2 * Math.PI * f / fs));
        var den = 1 + k.A1 * z + k.A2 * z * z;
        return den != Complex.Zero ? (k.B0 + k.B1 * z + k.B2 * z * z) / den
                                   : new Complex(double.PositiveInfinity, 0);
    }

    public static Complex ChainResponse(IEnumerable<Coeffs> chain, double f, double fs = FsDefault)
    {
        var h = Complex.One;
        foreach (var k in chain) h *= Response(k, f, fs);
        return h;
    }

    /// <summary>Magnitude response of a chain in dB (-240 below 1e-12).</summary>
    public static double[] ChainResponseDb(IReadOnlyList<Coeffs> chain, IReadOnlyList<double> freqs, double fs = FsDefault)
    {
        var o = new double[freqs.Count];
        for (int i = 0; i < freqs.Count; i++)
        {
            double m = ChainResponse(chain, freqs[i], fs).Magnitude;
            o[i] = m > 1e-12 ? 20 * Math.Log10(m) : -240.0;
        }
        return o;
    }

    public static double[] LogFreqs(int n = 160, double lo = 20.0, double hi = 20000.0)
        => Enumerable.Range(0, n).Select(i => lo * Math.Pow(hi / lo, (double)i / (n - 1))).ToArray();

    /// <summary>Rounds to Q3.21 (half to even, like Python); checks range and stability.</summary>
    public static (int[] Raw, Coeffs Q) Quantize(Coeffs k)
    {
        var v = k.ToArray();
        if (!v.All(double.IsFinite)) throw new ArgumentException("Five finite coefficients expected.");
        var raw = v.Select(x => RoundEven(x * Q21)).ToArray();
        if (raw.Any(x => Math.Abs(x) > CoeffLimit * Q21))
            throw new ArgumentException("Coefficient outside +-4 (Q3.21); filter not representable.");
        var q = Coeffs.From(raw.Select(x => x / Q21).ToArray());
        if (!(Math.Abs(q.A2) < 1 && Math.Abs(q.A1) < 1 + q.A2))
            throw new ArgumentException("Quantised filter would be unstable.");
        return (raw.Select(x => (int)x).ToArray(), q);
    }

    public static byte[] ToQ21Bytes(IEnumerable<int> raw)
    {
        var o = new List<byte>();
        foreach (int v in raw) o.AddRange(S24.Bytes(v));
        return o.ToArray();
    }

    /// <summary>Maximum |H_candidate - scale*H_original| on the unit circle. Denominators must be
    /// identical and strictly stable; extrema are found analytically (no frequency grid).</summary>
    public static double MaxTransferError(Coeffs original, Coeffs candidate, double scale)
    {
        if (original.A1 != candidate.A1 || original.A2 != candidate.A2)
            throw new ArgumentException("The denominators must be identical.");
        double a1 = original.A1, a2 = original.A2;
        if (!(Math.Abs(a2) < 1 && Math.Abs(a1) < 1 + a2))
            throw new ArgumentException("Unstable or marginally stable filter; no attenuation test.");
        double e0 = candidate.B0 - scale * original.B0, e1 = candidate.B1 - scale * original.B1,
               e2 = candidate.B2 - scale * original.B2;
        double A = 4 * e0 * e2, B = 2 * e1 * (e0 + e2), C = (e0 - e2) * (e0 - e2) + e1 * e1;
        double a = 4 * a2, b = 2 * a1 * (1 + a2), c = (1 - a2) * (1 - a2) + a1 * a1;
        double u = A * b - B * a, v = 2 * (A * c - C * a), t = B * c - C * b;
        var points = new List<double> { -1.0, 1.0 };
        if (u == 0)
        {
            if (v != 0) points.Add(-t / v);
        }
        else
        {
            double disc = v * v - 4 * u * t;
            if (disc >= 0)
            {
                double qq = -.5 * (v + Math.CopySign(Math.Sqrt(disc), v));
                if (qq != 0) { points.Add(qq / u); points.Add(t / qq); }
                else points.Add(-v / (2 * u));
            }
        }
        double max = 0.0;
        foreach (double x in points)
        {
            if (x < -1 || x > 1) continue;
            var z = new Complex(x, -Math.Sqrt(Math.Max(0.0, 1 - x * x)));
            double err = ((e0 + e1 * z + e2 * z * z) / (1 + a1 * z + a2 * z * z)).Magnitude;
            max = Math.Max(max, err);
        }
        return max;
    }
}

/// <summary>Signed 24-bit big-endian helpers.</summary>
public static class S24
{
    public static int Read(ReadOnlySpan<byte> d, int i)
    {
        int v = (d[i] << 16) | (d[i + 1] << 8) | d[i + 2];
        return (v & 0x800000) != 0 ? v - 0x1000000 : v;
    }

    /// <summary>Unsigned 24-bit big-endian.</summary>
    public static int ReadU(ReadOnlySpan<byte> d, int i) => (d[i] << 16) | (d[i + 1] << 8) | d[i + 2];

    public static void WriteU(Span<byte> d, int i, int v)
    {
        if (v < 0 || v > 0xFFFFFF) throw new ArgumentException($"{v} does not fit in 24 bits.");
        d[i] = (byte)(v >> 16); d[i + 1] = (byte)(v >> 8); d[i + 2] = (byte)v;
    }

    public static double Q21(ReadOnlySpan<byte> d, int i) => Read(d, i) / Biquad.Q21;
    public static double Q23(ReadOnlySpan<byte> d, int i) => Read(d, i) / 8388608.0;

    public static byte[] Bytes(int v)
    {
        if (v < -0x800000 || v > 0x7FFFFF) throw new OverflowException($"{v} does not fit in 24 bits.");
        int u = v & 0xFFFFFF;
        return [(byte)(u >> 16), (byte)(u >> 8), (byte)u];
    }

    public static byte[] UBytes(int v) => [(byte)(v >> 16), (byte)(v >> 8), (byte)v];
}
