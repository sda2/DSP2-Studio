using Dsp2.Core;
using Xunit;

namespace Dsp2.Tests;

/// <summary>Polarity inversion (Mixer.Invert negates b0..b2): type, f0 and Q stay readable (Studio "?" chip, 05.12.2026).</summary>
public class InvertTests
{
    static Coeffs Neg(Coeffs k) => new(-k.B0, -k.B1, -k.B2, k.A1, k.A2);

    [ResearchTheory]
    [InlineData(FilterType.LowPass, 6070.0, 0.707, 0.0)]
    [InlineData(FilterType.HighPass, 180.0, 0.707, 0.0)]
    [InlineData(FilterType.PeakEq, 209.0, 2.0, -11.5)]
    public void InvertedFilterKeepsType(FilterType t, double f0, double q, double g)
    {
        var k = Biquad.Quantize(Biquad.Design(t, f0, q, g)).Q;
        var a = Biquad.Analyse(k);
        var b = Biquad.Analyse(Neg(k));
        Assert.False(a.Inverted);
        Assert.True(b.Inverted);
        Assert.Equal(a.Type, b.Type);
        Assert.Equal(a.F0!.Value, b.F0!.Value, 6);
        Assert.Equal(a.Gain, b.Gain, 6);
        Assert.True(Biquad.FlipsPolarity(b, Neg(k)));
    }

    [ResearchFact]
    public void InvertedIdentityAndConstant()
    {
        var id = Biquad.Analyse(new Coeffs(-1, 0.5, -0.25, -0.5, 0.25));
        Assert.Equal(FilterType.Identity, id.Type);
        Assert.True(id.Inverted);
        var c = new Coeffs(-1, 0, 0, 0, 0);
        Assert.True(Biquad.FlipsPolarity(Biquad.Analyse(c), c));
        Assert.False(Biquad.FlipsPolarity(Biquad.Analyse(Coeffs.Unity), Coeffs.Unity));
    }

    [ResearchFact]
    public void InvertTwiceRestoresAndStateFollowsData()
    {
        var cd = CodingFiles.Load(Path.Combine(Ref.Root, "data/device_backup/studio/studio_20261205_124247_436842.json"));
        int k = Enumerable.Range(0, Bank.NOut).First(o => !Mixer.IsInverted(cd, o) && Bank.SignalGraph(cd)[o].Chain.Count > 0 &&
                                                         Bank.SignalGraph(cd)[o].Chain.Any(n => Bank.RecordOutputs(cd)[n].Count == 1));
        var before = cd.Clone();
        var lp = Crossover.Find(cd, k, false).Text;
        Mixer.Invert(cd, k);
        Assert.True(Mixer.IsInverted(cd, k));
        Assert.Equal(lp, Crossover.Find(cd, k, false).Text);
        Mixer.Invert(cd, k);
        Assert.False(Mixer.IsInverted(cd, k));
        Assert.All(before.Numbers, n => Assert.Equal(before[n], cd[n]));
    }
}

/// <summary>Sub outputs: unused bass path slots count as room for a crossover (Studio, 05.12.2026).</summary>
public class BassSlotCrossoverTests
{
    [ResearchFact]
    public void HighPassUsesUnusedBassSlots()
    {
        var cd = CodingFiles.Load(Path.Combine(Ref.Root, "data/device_backup/studio/studio_20261205_124247_436842.json"));
        int k = Enumerable.Range(0, Bank.NOut).First(o => Bank.SignalGraph(cd)[o].Source.IsSum);
        foreach (var t in Bank.DecodeTailFilters(cd).Take(6)) Bank.BypassRecord(cd, t.N);
        foreach (int n in Bank.SignalGraph(cd)[k].Chain.ToList()) Mixer.Remove(cd, n);
        // occupy all free main records except one, like the Studio screenshot (1 free)
        var free = Mixer.Free(cd, DelayMod.ReservedRecords);
        foreach (int n in free.Skip(1)) Bank.AppendRecord(cd, 0, n);
        Assert.Equal(6, Crossover.FreeTailSlots(cd, k).Count);
        var msg = Crossover.Apply(cd, k, true, new XoSpec(XoKind.LinkwitzRiley, 24, 80), DelayMod.ReservedRecords);
        var sec = Crossover.Find(cd, k, true);
        Assert.Equal(2, sec.Members.Count);
        Assert.All(sec.Members, n => Assert.True(n >= Bank.NRec));
        Assert.Equal(XoKind.LinkwitzRiley, sec.Spec!.Kind);
        Assert.DoesNotContain("taken from the free", msg);
        Assert.Single(Mixer.Free(cd, DelayMod.ReservedRecords));
        Assert.Equal(4, Crossover.FreeTailSlots(cd, k).Count);
    }
}

/// <summary>Subwoofer outputs without a filter of their own: a neutral stage makes mute and invert possible.</summary>
public class OwnStageTests
{
    [ResearchFact]
    public void SubGetsOwnStageForInvertAndMute()
    {
        var cd = CodingFiles.Load(Path.Combine(Ref.Root, "data/device_backup/studio/studio_20261205_124247_436842.json"));
        int k = Enumerable.Range(0, Bank.NOut).First(o => Bank.SignalGraph(cd)[o].Source.IsSum);
        foreach (int n in Bank.SignalGraph(cd)[k].Chain.ToList()) Mixer.Remove(cd, n);
        Assert.False(Mixer.CanInvert(cd, k));
        Assert.Null(Bank.MuteRecordFor(cd, k));
        var resp = Biquad.ChainResponseDb(Bank.OutputChainCoeffs(cd, k), [50.0, 100.0]);
        int st = Mixer.AddOwnStage(cd, k, DelayMod.ReservedRecords);
        Assert.Equal(resp, Biquad.ChainResponseDb(Bank.OutputChainCoeffs(cd, k), [50.0, 100.0]));
        Assert.True(Mixer.CanInvert(cd, k));
        Assert.False(Mixer.IsInverted(cd, k));
        Assert.Equal(st, Mixer.Invert(cd, k));
        Assert.True(Mixer.IsInverted(cd, k));
        Assert.Equal(st, Mixer.Invert(cd, k));
        Assert.False(Mixer.IsInverted(cd, k));
        Assert.Equal(st, Bank.MuteOutput(cd, k));
        Assert.True(Bank.IsOutputMuted(cd, k));
    }
}

/// <summary>Studio names: muted outputs keep their name, bass path outputs stay subwoofers (Studio, 05.12.2026).</summary>
public class StudioLabelTests
{
    [ResearchFact]
    public void SubStaysSubwooferWhenMutedOrCrossedHigher()
    {
        var cd = CodingFiles.Load(Path.Combine(Ref.Root, "data/device_backup/studio/studio_20261205_124247_436842.json"));
        int k = Enumerable.Range(0, Bank.NOut).First(o => Bank.SignalGraph(cd)[o].Source.IsSum);
        var res = DelayMod.ReservedRecords;
        Crossover.Apply(cd, k, false, new XoSpec(XoKind.LinkwitzRiley, 24, 80), res);
        Crossover.Apply(cd, k, true, new XoSpec(XoKind.LinkwitzRiley, 24, 30), res);
        Assert.Equal("Tiefton", Mapping.CodingLabels(cd)[k].Role);          // Python-compatible band rule
        Assert.Equal("Subwoofer", Mapping.StudioLabels(cd)[k].Role);
        if (Bank.MuteRecordFor(cd, k) == null) Mixer.AddOwnStage(cd, k, res);
        Bank.MuteOutput(cd, k);
        Assert.Equal("stumm", Mapping.CodingLabels(cd)[k].Role);
        Assert.Equal("Subwoofer", Mapping.StudioLabels(cd)[k].Role);
        Assert.StartsWith("Subwoofer", Mapping.StudioLabels(cd)[k].Speaker);
        int front = Enumerable.Range(0, Bank.NOut).First(o => !Bank.SignalGraph(cd)[o].Source.IsSum && !Bank.SignalGraph(cd)[o].Source.IsNull);
        Assert.Equal(Mapping.CodingLabels(cd)[front].Role, Mapping.StudioLabels(cd)[front].Role);
    }
}

/// <summary>Copy output settings (Studio "Copy to…", 06.12.2026): the target's chain becomes an exact copy of the source.</summary>
public class CopyOutputTests
{
    static CodingData Load() => CodingFiles.Load(Path.Combine(Ref.Root, "data/device_backup/studio/studio_20261205_124247_436842.json"));
    static readonly double[] F = [30, 60, 100, 200, 500, 1000, 2000, 5000, 10000, 16000];

    /// <summary>The dataset has no free biquad: take two EQ bands off output 8.</summary>
    static void FreeTwo(CodingData cd)
    {
        foreach (int n in Bank.SignalGraph(cd)[8].Chain.Skip(2).Take(2).ToList()) Mixer.Remove(cd, n);
    }

    [ResearchFact]
    public void LeftToRightMakesChainsEqual()
    {
        var cd = Load();
        var res = DelayMod.ReservedRecords;
        FreeTwo(cd);
        // make left different first: extra EQ band on output 0
        Mixer.AddEq(cd, 0, res);
        int freeBefore = Mixer.Free(cd, res).Count;
        int lenL = Bank.SignalGraph(cd)[0].Chain.Count, lenR = Bank.SignalGraph(cd)[1].Chain.Count;
        var made = Mixer.CopyFilters(cd, 0, 1, res);
        Assert.Equal(lenL, made.Count);
        Assert.Equal(Biquad.ChainResponseDb(Bank.OutputChainCoeffs(cd, 0), F), Biquad.ChainResponseDb(Bank.OutputChainCoeffs(cd, 1), F));
        var l = Bank.SignalGraph(cd)[0].Chain; var r = Bank.SignalGraph(cd)[1].Chain;
        Assert.Empty(l.Intersect(r));
        Assert.Equal(l.Select(n => Bank.FilterCoeffs(cd, n)), r.Select(n => Bank.FilterCoeffs(cd, n)));
        Assert.Equal(freeBefore - (lenL - lenR), Mixer.Free(cd, res).Count);
        Assert.Equal(Mixer.InputOf(Load(), 1), Mixer.InputOf(cd, 1));            // input of the target stays
        Mixer.CopyLevel(cd, 0, 1);
        Assert.Equal(Bank.DacLevels(cd)[0].Raw, Bank.DacLevels(cd)[1].Raw);
    }

    [ResearchFact]
    public void InvertAndMuteAreCopied()
    {
        var cd = Load();
        var res = DelayMod.ReservedRecords;
        Mixer.Invert(cd, 2);
        Mixer.CopyFilters(cd, 2, 3, res);
        Assert.True(Mixer.IsInverted(cd, 3));
        Bank.MuteOutput(cd, 2);
        Mixer.CopyFilters(cd, 2, 3, res);
        Assert.True(Bank.IsOutputMuted(cd, 3));
    }

    [ResearchFact]
    public void SubwooferPairAndRefusals()
    {
        var cd = Load();
        var res = DelayMod.ReservedRecords;
        int a = Enumerable.Range(0, Bank.NOut).First(o => Bank.SignalGraph(cd)[o].Source.IsSum);
        int b = Mixer.Partner(a);
        Assert.True(Bank.SignalGraph(cd)[b].Source.IsSum);
        FreeTwo(cd);
        Mixer.AddEq(cd, a, res);
        Mixer.CopyFilters(cd, a, b, res);
        Assert.Equal(Biquad.ChainResponseDb(Bank.OutputChainCoeffs(cd, a), F), Biquad.ChainResponseDb(Bank.OutputChainCoeffs(cd, b), F));
        Assert.NotNull(Mixer.WhyNoCopy(cd, a, 0, res));                          // bass path vs. front
        Assert.NotNull(Mixer.WhyNoCopy(cd, 0, 0, res));
        var before = cd.Clone();
        Assert.Throws<ArgumentException>(() => Mixer.CopyFilters(cd, a, 0, res));
        Assert.All(before.Numbers, n => Assert.Equal(before[n], cd[n]));
    }

    [ResearchFact]
    public void NotEnoughBiquadsIsRefusedWithoutChange()
    {
        var cd = Load();
        var res = DelayMod.ReservedRecords;
        Assert.Empty(Mixer.Free(cd, res));
        Assert.Null(Mixer.WhyNoCopy(cd, 2, 3, res));                              // same length: works with 0 free
        Assert.Contains("Needs 6 biquads", Mixer.WhyNoCopy(cd, 2, 4, res));
        Mixer.CopyFilters(cd, 4, 2, res);                                         // shorter onto longer frees records
        Assert.Equal(4, Mixer.Free(cd, res).Count);
        Assert.Equal(Biquad.ChainResponseDb(Bank.OutputChainCoeffs(cd, 4), F), Biquad.ChainResponseDb(Bank.OutputChainCoeffs(cd, 2), F));
    }
}

/// <summary>Sum curve of several outputs (Studio V2 "Sum", 11.12.2026): complex sum of chain × level × delay.</summary>
public class SummationTests
{
    static CodingData Load() => CodingFiles.Load(Path.Combine(Ref.Root, "data/device_backup/studio/studio_20261205_124247_436842.json"));

    [ResearchFact]
    public void SingleOutputIsChainPlusLevel()
    {
        var cd = Load();
        double[] f = [50, 100, 1000, 5000];
        double lvl = Bank.DacLevels(cd)[2].Mdb;
        var chain = Biquad.ChainResponseDb(Bank.OutputChainCoeffs(cd, 2), f);
        var sum = Summation.SumDb(cd, [2], f, false, false);
        for (int i = 0; i < f.Length; i++) Assert.Equal(chain[i] - lvl, sum[i], 6);
    }

    [ResearchFact]
    public void EqualPairAddsSixDbAndInvertedPairCancels()
    {
        var cd = Load();
        var res = DelayMod.ReservedRecords;
        Mixer.CopyFilters(cd, 0, 1, res);
        Mixer.CopyLevel(cd, 0, 1);
        double[] f = [100, 200, 300];
        var one = Summation.SumDb(cd, [0], f, false, false);
        var two = Summation.SumDb(cd, [0, 1], f, false, false);
        for (int i = 0; i < f.Length; i++) Assert.Equal(one[i] + 20 * Math.Log10(2), two[i], 6);
        Mixer.Invert(cd, 1);
        var inv = Summation.SumDb(cd, [0, 1], f, false, false);
        Assert.All(inv, d => Assert.True(d < -100));
    }

    [ResearchFact]
    public void FineDelayMakesCombNotch()
    {
        var cd = Load();
        var res = DelayMod.ReservedRecords;
        Mixer.CopyFilters(cd, 0, 1, res);
        Mixer.CopyLevel(cd, 0, 1);
        var fine = Enumerable.Repeat(0, 12).ToList();
        fine[1] = 44;                                                   // ~1 ms -> first notch at fs/(2*44) ≈ 501 Hz
        Bank.FixCrc(cd);
        cd = DelayMod.Configure(cd, [0, 0, 0, 0], fine);
        Assert.Equal(DelayMod.Ms(44), Summation.DelayMs(cd, 1, true, false), 9);
        double notch = DelayMod.Fs / (2.0 * 44);
        double[] f = [notch, notch / 2];
        var s = Summation.SumDb(cd, [0, 1], f, true, false);
        var one = Summation.SumDb(cd, [0], f, true, false);
        Assert.True(s[0] < one[0] - 40);                                 // cancellation at the notch
        Assert.Equal(one[1] + 3.01, s[1], 1);                            // 90° apart: +3 dB
    }
}
