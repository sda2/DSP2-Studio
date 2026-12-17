using System.Numerics;

namespace Dsp2.Core;

/// <summary>Electrical sum of several outputs (Studio V2 "Sum" curve): every output contributes its filter chain
/// (polarity included, it lives in the coefficients), its converter level and its delay; the contributions add as
/// complex numbers, so phase and time differences show as dips or peaks. Assumes the same signal on every input
/// (mono test signal; the bass path then carries it at unity) and ideal speakers at equal distance: no acoustics.</summary>
public static class Summation
{
    /// <summary>Delay of output k in ms: delay mod (group of its input + fine value of the output) or BMW rear delay.</summary>
    public static double DelayMs(CodingData cd, int k, bool delayMod, bool rearDelay, double fs = Biquad.FsDefault)
    {
        var src = Bank.SignalGraph(cd)[k].Source;
        if (src.IsNull || src.Kind == SourceKind.Loop) return 0;
        if (delayMod)
        {
            var s = DelayMod.State(cd);
            if (!s.Complete) return 0;
            // groups VL VR HL HR sit on the inputs rx0..rx3 (before the filters); the bass path reads undelayed slots
            int g = src.Root is >= 52 and <= 55 ? s.Groups[src.Root - 52] : 0;
            if (g > DelayMod.GroupMax) g = 0;
            return DelayMod.Ms(g + s.Fine[k]);
        }
        if (rearDelay && Timing.RearDelay(cd, fs) is { } rd && rd.Outputs.Contains(k)) return rd.Ms;
        return 0;
    }

    /// <summary>Linear gain of the converter level of output k (0 when off).</summary>
    public static double LevelGain(CodingData cd, int k)
    {
        var d = Bank.DacLevels(cd).FirstOrDefault(x => x.K == k);
        if (d == null) return 1;
        return d.Mdb >= Bank.DacMaxDb ? 0 : Math.Pow(10, -d.Mdb / 20);
    }

    /// <summary>Complex response of output k: chain × level × delay.</summary>
    public static Complex[] OutputResponse(CodingData cd, int k, IReadOnlyList<double> freqs, bool delayMod, bool rearDelay,
                                           double fs = Biquad.FsDefault)
    {
        var o = new Complex[freqs.Count];
        var src = Bank.SignalGraph(cd)[k].Source;
        if (src.IsNull || src.Kind == SourceKind.Loop) return o;
        var chain = Bank.OutputChainCoeffs(cd, k);
        double gain = LevelGain(cd, k), tau = DelayMs(cd, k, delayMod, rearDelay, fs) / 1000;
        for (int i = 0; i < freqs.Count; i++)
            o[i] = Biquad.ChainResponse(chain, freqs[i], fs) * gain * Complex.FromPolarCoordinates(1, -2 * Math.PI * freqs[i] * tau);
        return o;
    }

    /// <summary>Magnitude in dB of the complex sum of the given outputs (-240 for silence).</summary>
    public static double[] SumDb(CodingData cd, IEnumerable<int> outputs, IReadOnlyList<double> freqs, bool delayMod, bool rearDelay,
                                 double fs = Biquad.FsDefault)
    {
        var sum = new Complex[freqs.Count];
        foreach (int k in outputs)
        {
            var r = OutputResponse(cd, k, freqs, delayMod, rearDelay, fs);
            for (int i = 0; i < sum.Length; i++) sum[i] += r[i];
        }
        return sum.Select(c => c.Magnitude > 1e-12 ? 20 * Math.Log10(c.Magnitude) : -240.0).ToArray();
    }
}
