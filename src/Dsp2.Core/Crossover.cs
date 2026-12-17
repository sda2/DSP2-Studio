namespace Dsp2.Core;

public enum XoKind { Off, Butterworth, LinkwitzRiley, Bessel }

public sealed record XoSpec(XoKind Kind, int Slope, double Freq)
{
    public string Short => Kind switch
    {
        XoKind.Butterworth => $"BW{Slope}", XoKind.LinkwitzRiley => $"LR{Slope}", XoKind.Bessel => $"BS{Slope}", _ => "off",
    };
}

/// <summary>High-pass or low-pass section of one output: the HP/LP biquads of its chain (main records,
/// and for a subwoofer the fixed bass-path biquads 40..45, shared by both bass outputs).</summary>
public sealed record XoSection(int Output, bool HighPass, List<int> Members, XoSpec? Spec, string Text, bool Shared);

/// <summary>Crossover types as cascades of biquads (one record each): Butterworth 6..48 dB/oct,
/// Linkwitz-Riley 12..48, Bessel 12/24 (-3 dB at the given frequency). Odd orders use one first-order
/// section. Detection compares the response of the existing section with every type.</summary>
public static class Crossover
{
    public static int[] Slopes(XoKind k) => k switch
    {
        XoKind.Butterworth => [6, 12, 18, 24, 36, 48],
        XoKind.LinkwitzRiley => [12, 24, 36, 48],
        XoKind.Bessel => [12, 24],
        _ => [],
    };

    public static string KindName(XoKind k) => k switch
    {
        XoKind.Butterworth => "Butterworth", XoKind.LinkwitzRiley => "Linkwitz-Riley", XoKind.Bessel => "Bessel", _ => "Off",
    };

    /// <summary>Second-order sections (f0 factor, Q) plus a first-order section flag, frequency 1.</summary>
    static (List<(double F, double Q)> Sos, int FirstOrder) Prototype(XoKind kind, int slope)
    {
        int n = slope / 6;
        var sos = new List<(double, double)>();
        int fo = 0;
        switch (kind)
        {
            case XoKind.Butterworth:
                for (int i = 1; i <= n / 2; i++) sos.Add((1.0, 1 / (2 * Math.Sin((2 * i - 1) * Math.PI / (2 * n)))));
                fo = n % 2;
                break;
            case XoKind.LinkwitzRiley:
            {
                var (b, f) = Prototype(XoKind.Butterworth, slope / 2);
                sos.AddRange(b);
                sos.AddRange(b);
                if (f == 1) sos.Add((1.0, 0.5));        // two first-order sections = one biquad, Q 0.5
                break;
            }
            case XoKind.Bessel:
                if (n == 2) sos.Add((1.27202, 0.57735));
                else if (n == 4) { sos.Add((1.43241, 0.52193)); sos.Add((1.60594, 0.80554)); }
                else throw new ArgumentException("Bessel: 12 or 24 dB/oct.");
                break;
            default: throw new ArgumentException("No crossover type.");
        }
        if (!Slopes(kind).Contains(slope)) throw new ArgumentException($"{KindName(kind)}: {slope} dB/oct not offered.");
        return (sos, fo);
    }

    /// <summary>First-order section by bilinear transform with pre-warping.</summary>
    public static Coeffs FirstOrder(bool highPass, double f0, double fs = Biquad.FsDefault)
    {
        double k = Math.Tan(Math.PI * f0 / fs);
        double a1 = (k - 1) / (k + 1);
        return highPass ? new Coeffs(1 / (1 + k), -1 / (1 + k), 0, a1, 0) : new Coeffs(k / (1 + k), k / (1 + k), 0, a1, 0);
    }

    /// <summary>Biquads of the section (one record each).</summary>
    public static List<Coeffs> Design(bool highPass, XoSpec spec, double fs = Biquad.FsDefault)
    {
        if (spec.Kind == XoKind.Off) return [];
        if (!(spec.Freq > 5 && spec.Freq < fs / 2 * 0.9)) throw new ArgumentException($"Frequency 5 .. {fs / 2 * 0.9:0} Hz.");
        var (sos, fo) = Prototype(spec.Kind, spec.Slope);
        var o = new List<Coeffs>();
        if (fo == 1) o.Add(FirstOrder(highPass, spec.Freq, fs));
        foreach (var (f, q) in sos)
        {
            double f0 = highPass ? spec.Freq / f : spec.Freq * f;
            o.Add(Biquad.Design(highPass ? FilterType.HighPass : FilterType.LowPass, f0, q, 0, fs));
        }
        return o;
    }

    public static int BiquadCount(XoSpec spec)
    {
        if (spec.Kind == XoKind.Off) return 0;
        var (sos, fo) = Prototype(spec.Kind, spec.Slope);
        return sos.Count + fo;
    }

    static bool IsHp(FilterType t) => t is FilterType.HighPass or FilterType.HpLike;

    public static string FreqText(double f) => f >= 1000 ? $"{f / 1000:0.0#} kHz" : $"{f:0} Hz";

    static readonly double[] CmpFreqs = Biquad.LogFreqs(48, 10, 20000);

    /// <summary>The HP or LP section of output k with the detected type.</summary>
    public static XoSection Find(CodingData cd, int k, bool highPass, double fs = Biquad.FsDefault)
    {
        var o = Bank.SignalGraph(cd)[k];
        var rows = Bank.DecodeFilters(cd, fs).ToDictionary(r => r.N);
        bool Match(FilterRecord r) => highPass ? IsHp(r.Analysis.Type) : r.Analysis.Type == FilterType.LowPass;
        var members = new List<int>();
        bool shared = false;
        if (o.Source.IsSum)
            foreach (var t in Bank.DecodeTailFilters(cd, fs).Take(6))
                if (Match(t)) { members.Add(t.N); shared = true; }
        var owners = Bank.RecordOutputs(cd);
        foreach (int n in o.Chain)
            if (Match(rows[n]))
            {
                members.Add(n);
                if (owners[n].Count > 1) shared = true;
            }
        if (members.Count == 0) return new XoSection(k, highPass, members, new XoSpec(XoKind.Off, 0, 0), "off", shared);
        var coeffs = members.Select(n => Bank.FilterCoeffs(cd, n)).ToList();
        var spec = Detect(highPass, coeffs, fs);
        var f0s = coeffs.Select(c => Biquad.Analyse(c, fs).F0 ?? 0).Where(f => f > 0).ToList();
        string text = spec != null ? $"{FreqText(spec.Freq)} · {spec.Short}"
            : f0s.Count == 0 ? $"custom ×{members.Count}"
            : f0s.Max() / f0s.Min() < 1.03 ? $"{FreqText(f0s.Average())} · custom ×{members.Count}"
            : $"{FreqText(f0s.Min()).Replace(" Hz", "")}–{FreqText(f0s.Max())} · ×{members.Count}";
        return new XoSection(k, highPass, members, spec, text, shared);
    }

    /// <summary>Type whose response matches the section within 0.5 dB (where above -24 dB; deeper the
    /// Q3.21 quantisation dominates), else null.</summary>
    public static XoSpec? Detect(bool highPass, IReadOnlyList<Coeffs> section, double fs = Biquad.FsDefault)
    {
        var have = Biquad.ChainResponseDb(section, CmpFreqs, fs);
        // cut-off estimate: where the section crosses -3 dB (LR: -6 dB, refined per candidate below)
        XoSpec? best = null;
        double bestErr = 0.5;
        foreach (var kind in new[] { XoKind.Butterworth, XoKind.LinkwitzRiley, XoKind.Bessel })
            foreach (int slope in Slopes(kind))
            {
                var probe = new XoSpec(kind, slope, 1000);
                if (BiquadCount(probe) != section.Count) continue;
                double target = kind == XoKind.LinkwitzRiley ? -6.0206 : -3.0103;
                double? fc = Crossing(section, target, fs);
                if (fc is not double f) continue;
                var cand = new XoSpec(kind, slope, f);
                List<Coeffs> d;
                try { d = Design(highPass, cand, fs); } catch (ArgumentException) { continue; }
                var want = Biquad.ChainResponseDb(d, CmpFreqs, fs);
                double err = 0;
                for (int i = 0; i < CmpFreqs.Length; i++)
                    if (have[i] > -24 || want[i] > -24) err = Math.Max(err, Math.Abs(have[i] - want[i]));
                if (err < bestErr) { bestErr = err; best = cand with { Freq = f >= 1000 ? Math.Round(f / 10) * 10 : f >= 100 ? Math.Round(f) : Math.Round(f * 2) / 2 }; }
            }
        return best;
    }

    /// <summary>Frequency where the section magnitude crosses target dB (bisection on a log grid).</summary>
    static double? Crossing(IReadOnlyList<Coeffs> section, double target, double fs)
    {
        double Db(double f) => 20 * Math.Log10(Math.Max(Biquad.ChainResponse(section, f, fs).Magnitude, 1e-12));
        var grid = Biquad.LogFreqs(200, 5, fs / 2 * 0.98);
        for (int i = 1; i < grid.Length; i++)
        {
            double a = Db(grid[i - 1]) - target, b = Db(grid[i]) - target;
            if (Math.Sign(a) == Math.Sign(b)) continue;
            double lo = grid[i - 1], hi = grid[i];
            for (int j = 0; j < 40; j++)
            {
                double mid = Math.Sqrt(lo * hi);
                if (Math.Sign(Db(mid) - target) == Math.Sign(a)) lo = mid; else hi = mid;
            }
            return Math.Sqrt(lo * hi);
        }
        return null;
    }

    /// <summary>Replaces the section by the given type. Reuses its biquads (bass-path biquads first),
    /// takes free records if more are needed (inserted next to the section), unhooks surplus main
    /// records and sets surplus bass-path biquads to pass-through. Throws if biquads are missing.</summary>
    /// <summary>Unused (pass-through) slots of the fixed bass path, usable by a sum-fed output k; else empty.</summary>
    public static List<int> FreeTailSlots(CodingData cd, int k, double fs = Biquad.FsDefault)
        => Bank.SignalGraph(cd)[k].Source.IsSum
            ? Bank.DecodeTailFilters(cd, fs).Take(6).Where(t => t.Type == FilterType.Identity && !t.Analysis.Inverted).Select(t => t.N).ToList()
            : [];

    public static string Apply(CodingData cd, int k, bool highPass, XoSpec spec, IEnumerable<int>? reserved = null,
                               double fs = Biquad.FsDefault)
    {
        var sec = Find(cd, k, highPass, fs);
        var owners = Bank.RecordOutputs(cd);
        if (sec.Members.Any(n => n < Bank.NRec && owners[n].Count > 1))
            throw new ArgumentException("A filter of this section feeds several outputs; split it in Expert › Routing first.");
        var designs = Design(highPass, spec, fs);
        var tail = sec.Members.Where(n => n >= Bank.NRec).ToList();
        var main = sec.Members.Where(n => n < Bank.NRec).ToList();
        // subwoofer outputs: unused (pass-through) slots of the fixed bass path come before free main records
        int spare = designs.Count - tail.Count - main.Count;
        if (spare > 0) tail.AddRange(FreeTailSlots(cd, k, fs).Take(spare));
        var slots = tail.Concat(main).ToList();
        int need = designs.Count - slots.Count;
        var extra = new List<int>();
        if (need > 0)
        {
            var free = Mixer.Free(cd, reserved);
            if (free.Count < need)
                throw new ArgumentException($"{KindName(spec.Kind)} {spec.Slope} dB/oct needs {designs.Count} biquads, this output has " +
                                            $"{slots.Count} for it and {free.Count} are free. Choose a lower slope or remove a filter elsewhere.");
            extra = free.Take(need).ToList();
        }
        // quantise everything first so a failure leaves the data unchanged
        foreach (var c in designs) Biquad.Quantize(c);
        for (int i = 0; i < designs.Count && i < slots.Count; i++) Bank.SetFilterCoefficients(cd, slots[i], designs[i]);
        for (int i = designs.Count; i < slots.Count; i++)
        {
            if (slots[i] >= Bank.NRec) Bank.SetFilterCoefficients(cd, slots[i], Coeffs.Unity);
            else Bank.UnhookRecord(cd, slots[i]);
        }
        if (extra.Count > 0)
        {
            var chain = Bank.SignalGraph(cd)[k].Chain.ToList();
            var kept = main.Take(Math.Max(0, designs.Count - tail.Count)).ToList();
            int pos = kept.Count > 0 ? chain.IndexOf(kept[^1]) + 1 : highPass ? 0 : chain.Count;
            for (int j = 0; j < extra.Count; j++)
            {
                Bank.SetFilterCoefficients(cd, extra[j], designs[slots.Count + j]);
                Mixer.Insert(cd, k, extra[j], pos + j);
            }
        }
        var what = spec.Kind == XoKind.Off ? "off" : $"{KindName(spec.Kind)} {spec.Slope} dB/oct at {FreqText(spec.Freq)}";
        var freed = Math.Max(0, slots.Count - designs.Count);
        return $"Output {k} {(highPass ? "high-pass" : "low-pass")}: {what} ({designs.Count} biquad(s)" +
               (extra.Count > 0 ? $", {extra.Count} taken from the free ones" : "") +
               (freed > 0 ? $", {freed} released" : "") + ").";
    }
}
