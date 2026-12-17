using Dsp2.Core;
using Xunit;

namespace Dsp2.Tests;

/// <summary>Studio V2 operations: input mapping, drag-and-drop chain edits, crossover types.</summary>
public class MixerTests
{
    static CodingData Bmw() => CodingFiles.Load(Path.Combine(Ref.Root, "data/device_backup/DSP2_9125751_HW04_SW02_DI06_CI02_Backup.json"));
    static readonly double[] F = Biquad.LogFreqs(60);

    static double[] Resp(CodingData cd, int k) => Biquad.ChainResponseDb(Bank.OutputChainCoeffs(cd, k), F);

    static void Same(double[] a, double[] b, double tol = 1e-6)
    {
        for (int i = 0; i < a.Length; i++) Assert.InRange(a[i] - b[i], -tol, tol);
    }

    [ResearchFact]
    public void MoveWithinChainKeepsResponseAndOtherOutputs()
    {
        var cd = Bmw();
        var before = Enumerable.Range(0, 12).Select(k => Resp(cd, k)).ToList();
        var chain = Bank.SignalGraph(cd)[2].Chain.ToList();          // 5, 22, 23, 24, 35, 27
        Assert.True(Mixer.Move(cd, chain[^1], 2, 0));                 // LP to the front
        var after = Bank.SignalGraph(cd)[2].Chain.ToList();
        Assert.Equal(chain[^1], after[0]);
        Assert.Equal(chain.Order(), after.Order());
        for (int k = 0; k < 12; k++) Same(before[k], Resp(cd, k), 1e-3);  // linear chain: order does not matter (lag aside)
        Assert.Empty(Bank.RoutingCycles(cd));
        Assert.False(Mixer.Move(cd, after[0], 2, 1));                 // same place: nothing to do
    }

    [ResearchFact]
    public void MoveToOtherOutputAndRemove()
    {
        var cd = Bmw();
        int eq = Bank.SignalGraph(cd)[4].Chain[^1];                   // tweeter EQ bq20
        Mixer.Move(cd, eq, 5, 1);
        Assert.DoesNotContain(eq, Bank.SignalGraph(cd)[4].Chain);
        Assert.Equal(eq, Bank.SignalGraph(cd)[5].Chain[1]);
        Mixer.Remove(cd, eq);
        Assert.Contains(eq, Mixer.Free(cd));
        Assert.Single(Bank.SignalGraph(cd)[4].Chain);
        Assert.Equal(2, Bank.SignalGraph(cd)[5].Chain.Count);
        Assert.Equal(52, Mixer.InputOf(cd, 4));                       // input unchanged
    }

    [ResearchFact]
    public void FixedFiltersCannotMove()
    {
        var cd = Bmw();
        Assert.NotNull(Mixer.WhyFixed(cd, 40));
        Assert.Throws<ArgumentException>(() => Mixer.Move(cd, 41, 2, 0));
    }

    [ResearchFact]
    public void SetInputViaRouting1()
    {
        var cd = Bmw();
        Assert.Equal(54, Mixer.InputOf(cd, 8));
        Mixer.SetInput(cd, 8, 52);
        Assert.Equal(52, Mixer.InputOf(cd, 8));
        Assert.Equal(SourceKind.Channel, Bank.SignalGraph(cd)[8].Source.Kind);
        Assert.Equal(55, Mixer.InputOf(cd, 9));                       // neighbour untouched
        Mixer.SetInput(cd, 6, 56);                                     // unused output gets the bass path
        Assert.Equal(56, Mixer.InputOf(cd, 6));
    }

    [ResearchFact]
    public void AddEqUsesFreeRecordAndRespectsReservation()
    {
        var cd = Bmw();
        int n = Mixer.AddEq(cd, 4);
        Assert.Equal(36, n);
        Assert.Equal(n, Bank.SignalGraph(cd)[4].Chain[^1]);
        var cd2 = Bmw();
        Assert.Throws<ArgumentException>(() => Mixer.AddEq(cd2, 4, DelayMod.ReservedRecords));
    }

    [ResearchTheory]
    [InlineData(XoKind.Butterworth, 12, -3.0103)]
    [InlineData(XoKind.Butterworth, 18, -3.0103)]
    [InlineData(XoKind.Butterworth, 48, -3.0103)]
    [InlineData(XoKind.LinkwitzRiley, 24, -6.0206)]
    [InlineData(XoKind.LinkwitzRiley, 36, -6.0206)]
    [InlineData(XoKind.Bessel, 12, -3.0103)]
    [InlineData(XoKind.Bessel, 24, -3.0103)]
    public void DesignHitsCutoff(XoKind kind, int slope, double db)
    {
        foreach (bool hp in new[] { true, false })
        {
            var d = Crossover.Design(hp, new XoSpec(kind, slope, 1000));
            Assert.Equal(Crossover.BiquadCount(new XoSpec(kind, slope, 1000)), d.Count);
            double at = 20 * Math.Log10(Biquad.ChainResponse(d, 1000).Magnitude);
            Assert.InRange(at, db - 0.05, db + 0.05);
            // slope one octave deep into the stop band, roughly slope dB below (bilinear warping aside)
            double stop = 20 * Math.Log10(Biquad.ChainResponse(d, hp ? 125 : 8000).Magnitude);
            Assert.True(stop < -slope * (kind == XoKind.Bessel ? 2.0 : 2.5), $"{kind}{slope} hp={hp}: {stop:F1} dB at 3 octaves");
        }
    }

    [ResearchFact]
    public void LinkwitzRileySumIsFlat()
    {
        var hp = Crossover.Design(true, new XoSpec(XoKind.LinkwitzRiley, 24, 800));
        var lp = Crossover.Design(false, new XoSpec(XoKind.LinkwitzRiley, 24, 800));
        foreach (double f in F)
        {
            var s = Biquad.ChainResponse(hp, f) + Biquad.ChainResponse(lp, f);
            Assert.InRange(20 * Math.Log10(s.Magnitude), -0.1, 0.1);
        }
    }

    [ResearchFact]
    public void DetectsExistingSections()
    {
        var cd = Bmw();
        var hp = Crossover.Find(cd, 2, true);
        Assert.Equal(XoKind.Butterworth, hp.Spec!.Kind);
        Assert.Equal(12, hp.Spec.Slope);
        Assert.InRange(hp.Spec.Freq, 175, 185);
        var lp = Crossover.Find(cd, 10, false);                       // subwoofer: 5 bass-path low-passes
        Assert.Equal(5, lp.Members.Count);
        Assert.True(lp.Shared);
        Assert.Null(lp.Spec);
        Assert.Equal("off", Crossover.Find(cd, 4, false).Text);
    }

    [ResearchFact]
    public void SubwooferLr24FreesBassPathBiquads()
    {
        var cd = Bmw();
        var msg = Crossover.Apply(cd, 10, false, new XoSpec(XoKind.LinkwitzRiley, 24, 80));
        Assert.Contains("3 released", msg);
        var lp = Crossover.Find(cd, 10, false);
        Assert.Equal(XoKind.LinkwitzRiley, lp.Spec!.Kind);
        Assert.Equal(2, lp.Members.Count);
        Assert.Equal(3, Bank.DecodeTailFilters(cd).Take(6).Count(t => t.Analysis.Type == FilterType.Identity));
        Assert.Equal(lp.Spec, Crossover.Find(cd, 11, false).Spec);    // shared by both bass outputs
    }

    [ResearchFact]
    public void SteeperSlopeTakesFreeRecordsAndDetectsBack()
    {
        var cd = Bmw();
        Crossover.Apply(cd, 2, true, new XoSpec(XoKind.Butterworth, 24, 200));
        var hp = Crossover.Find(cd, 2, true);
        Assert.Equal(new XoSpec(XoKind.Butterworth, 24, 200), hp.Spec);
        Assert.Equal(2, hp.Members.Count);
        Assert.Equal(7, Bank.SignalGraph(cd)[2].Chain.Count);
        Assert.Equal(3, Mixer.Free(cd).Count);
        Assert.Empty(Bank.RoutingCycles(cd));
        // back to 12 dB releases the record again; off removes the section
        Crossover.Apply(cd, 2, true, new XoSpec(XoKind.LinkwitzRiley, 12, 200));
        Assert.Equal(4, Mixer.Free(cd).Count);
        Crossover.Apply(cd, 2, true, new XoSpec(XoKind.Off, 0, 0));
        Assert.Equal("off", Crossover.Find(cd, 2, true).Text);
        Assert.Equal(5, Mixer.Free(cd).Count);
    }

    [ResearchFact]
    public void NotEnoughBiquadsLeavesDataUnchanged()
    {
        var cd = Bmw();
        var before = Bank.Stream(cd)!.ToArray();
        Assert.Throws<ArgumentException>(() => Crossover.Apply(cd, 2, true, new XoSpec(XoKind.Butterworth, 48, 200), DelayMod.ReservedRecords));
        Assert.Equal(before, Bank.Stream(cd));
    }
}
