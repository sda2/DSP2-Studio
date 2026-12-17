namespace Dsp2.Core;

public sealed record LiveStep(string Text, byte[] Frame);
public sealed record LivePlan(List<LiveStep> Steps, List<string> Notes);

/// <summary>Live transfer into DSP RAM without EEPROM (until the next filter reload). Every bank range
/// has a 1C command that sends the same packet as the filter loader (research report BUSNACHRICHTEN_2026-10-24 (not published) 3.4):
/// 1C 20/21 routing 1/2, 1C 22 i s record, 1C 11 DAC levels, 1C 13 channel flags, 1C 26 10 limiter,
/// 1C 26 i sum path biquad. No live command: 846..852 (MCU 39:86DF), 853..872 (bass branch).
/// The firmware checks nothing; all checks are here.</summary>
public static class Live
{
    public const byte Record = 0x22, Dac = 0x11, Flags = 0x13, Sum = 0x26, SumLimiter = 0x10;
    public static readonly byte[] RoutingCmds = [0x20, 0x21];
    public const int MuteMdb = 60000;
    public const double MaxGainDb = 12.0;
    public const int SumOffset = 756, LimiterOffset = 740, DacOffset = Bank.LevelBase, FlagsOffset = Bank.LevelBase + 24;
    static readonly (int A, int B, string What)[] NotLive =
        [(846, 853, "MCU values 846..852 (39:86DF)"), (853, 873, "Bass branch 853..872 (X:$D0)")];

    /// <summary>Append-only log of everything sent live (null = no log).</summary>
    public static string? LogPath { get; set; }

    public static void Log(string line)
    {
        if (LogPath == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            TextFile.Append(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + "\n");
        }
        catch (IOException e) { Console.Error.WriteLine($"Log not written: {e.Message}"); }
    }

    public static (int I, byte Src, byte[] Coeff) RecordData(CodingData cd, int n)
    {
        if (n < 0 || n >= Bank.NRec) throw new ArgumentException($"Record 0..{Bank.NRec - 1}");
        var s = Bank.Stream(cd) ?? throw new ArgumentException("Filter bank incomplete.");
        int off = Bank.HeaderLen + n * Bank.RecLen;
        return (n, s[off + 1], s[(off + 2)..(off + Bank.RecLen)]);
    }

    /// <summary>DS2 telegram 6A 16 1C 22 i s c0..c14 XOR.</summary>
    public static byte[] RecordFrame(int i, int src, byte[] coeff)
    {
        if (coeff.Length != 15) throw new ArgumentException("15 coefficient bytes expected");
        return Ds2.Build(Ds2.CmdControl, new byte[] { Record, (byte)i, (byte)src }.Concat(coeff).ToArray());
    }

    /// <summary>Packet the MCU sends to target 2 from it (like 38:B979, 24 bytes).</summary>
    public static byte[] RecordPacket(int i, int src, byte[] coeff)
        => new byte[] { 0x00, 0x10, 0x08, (byte)((6 * i) >> 4), (byte)(6 * i * 16), 0x04, 0x00, 0x00, (byte)src }.Concat(coeff).ToArray();

    /// <summary>Checks 5 coefficients before sending live: representable in Q3.21, stable after
    /// quantisation, gain between 0 Hz and fs/2 at most maxGainDb. Returns (15 bytes, peak dB).</summary>
    public static (byte[] Coeff, double Peak) RecordCheck(Coeffs coeffs, double fs = Biquad.FsDefault, double maxGainDb = MaxGainDb)
    {
        var (raw, q) = Biquad.Quantize(coeffs);
        var freqs = new[] { 0.0 }.Concat(Biquad.LogFreqs(400, 10.0, fs / 2 * 0.999)).Append(fs / 2).ToArray();
        double peak = Biquad.ChainResponseDb([q], freqs, fs).Max();
        if (peak > maxGainDb)
            throw new ArgumentException($"Peak gain {peak:+0.0;-0.0} dB above the limit {maxGainDb:+0.0;-0.0} dB; raise it deliberately with --max-gain-db.");
        return (Biquad.ToQ21Bytes(raw), peak);
    }

    /// <summary>Diagnostic blocks that hold record n (17 bytes).</summary>
    public static List<int> RecordBlocks(int n)
    {
        int off = Bank.HeaderLen + n * Bank.RecLen;
        return Enumerable.Range(off, Bank.RecLen).Select(o => Bank.FirstBlock + o / 16).Distinct().Order().ToList();
    }

    public static byte[] DeviceRecord(ILink link, int n)
    {
        int off = Bank.HeaderLen + n * Bank.RecLen;
        var blocks = RecordBlocks(n);
        var data = blocks.SelectMany(b => Ds2.Payload(link.Transact(Ds2.Build(Ds2.CmdReadBlock, (byte)b)))).ToArray();
        int start = off - (blocks[0] - Bank.FirstBlock) * 16;
        return data[start..(start + Bank.RecLen)];
    }

    static JsonIdent CheckSession(ILink link, Action<string> log)
    {
        System.Text.Json.Nodes.JsonObject info;
        try { info = Device.Identify(link); }
        catch (NegativeResponseException e)
        {
            throw new InvalidOperationException($"Ident refused ({e.Message}); no diagnostic session (vehicle standing, amplifier on).");
        }
        log($"Ident: {info.Str("sachnummer")} HW {info.Str("hw")} SW {info.Str("sw")} CI {info.Str("ci")} - diagnostic session OK");
        return new JsonIdent(info);
    }

    sealed record JsonIdent(System.Text.Json.Nodes.JsonObject Info);

    /// <summary>Sends 1C 22 only after ident (diagnostic session) and device record = bank.</summary>
    public static byte[] SendRecordChecked(ILink link, CodingData cd, int i, byte[] coeff, string label = "", Action<string>? log = null)
    {
        log ??= Console.WriteLine;
        var (_, src, orig) = RecordData(cd, i);
        CheckSession(link, log);
        var dev = DeviceRecord(link, i);
        var bank = Bank.Stream(cd)!.AsSpan(Bank.HeaderLen + i * Bank.RecLen, Bank.RecLen).ToArray();
        if (!dev.AsSpan().SequenceEqual(bank))
            throw new InvalidOperationException($"Device record {i} differs from {(label == "" ? "the bank" : label)}:\n" +
                                                $"  device {Hex.Of(dev)}\n  file   {Hex.Of(bank)}\nRead the current bank first.");
        log($"Device record {i} = bank; return path secured");
        Log($"SEND {link.Port} record {i} source {src:X2} old {Hex.Of(orig, "")} new {Hex.Of(coeff, "")}");
        var resp = link.Transact(RecordFrame(i, src, coeff));
        Log($"ANSWER {Hex.Of(resp)}");
        return resp;
    }

    static byte[] DacFrame(IEnumerable<int> mdb)
        => Ds2.Build(Ds2.CmdControl, new[] { Dac }.Concat(mdb.SelectMany(v => new[] { (byte)(v >> 8), (byte)v })).ToArray());

    /// <summary>Telegrams that move the DSP from cur to target. base = stored bank in the device (return
    /// path and reference of the checks), cur = what runs in the DSP now (default base), full = send all
    /// parts, skip = records without filter content (delay mod 36..39). Refuses changed parts without
    /// live command, loops, unstable or too loud filters, DAC channels louder by more than maxGainDb.</summary>
    public static LivePlan BankPlan(CodingData baseData, CodingData target, CodingData? cur = null, double fs = Biquad.FsDefault,
                                    double maxGainDb = MaxGainDb, bool limiter = false, bool full = false,
                                    IReadOnlyCollection<int>? skip = null)
    {
        skip ??= [];
        var sb = Bank.Stream(baseData);
        var st = Bank.Stream(target);
        var sc = cur != null ? Bank.Stream(cur) : sb;
        if (sb == null || st == null || sc == null) throw new ArgumentException("Filter bank incomplete.");
        bool Eq(byte[] x, byte[] y, int a, int b) => x.AsSpan(a, b - a).SequenceEqual(y.AsSpan(a, b - a));
        foreach (var (a, b, what) in NotLive)
            if (!Eq(st, sb, a, b))
                throw new ArgumentException($"{what} changed; there is no live command for it. Test this bank by writing it.");
        if (!Eq(st, sb, LimiterOffset, LimiterOffset + 15) && !limiter)
            throw new ArgumentException("Sum path limiter (740..754) changed; send it live only with --limiter (not checked).");
        var cyc = Bank.RoutingCycles(target);
        if (cyc.Count > 0)
            throw new ArgumentException("Routing contains a loop: [" + string.Join(", ", cyc.Select(c => "[" + string.Join(", ", c) + "]")) + "]");
        bool Changed(int a, int b) => full || !Eq(st, sc, a, b);
        var steps = new List<LiveStep>();
        var notes = new List<string>();

        byte[] Check(int n, int off)
        {
            var nw = new Coeffs(S24.Q21(st, off), S24.Q21(st, off + 3), S24.Q21(st, off + 6), S24.Q21(st, off + 9), S24.Q21(st, off + 12));
            double lim = Eq(st, sb, off, off + 15) ? double.PositiveInfinity : maxGainDb;
            var (coeff, peak) = RecordCheck(nw, fs, lim);
            if (double.IsFinite(lim)) notes.Add($"bq{n}: changed, stable, peak {peak:+0.0;-0.0} dB");
            return coeff;
        }

        // DAC: first to the quieter attenuation of both states, finally the target value
        int[] dt = Bank.DacMdb(st), dc = Bank.DacMdb(sc), db = Bank.DacMdb(sb);
        for (int k = 0; k < 12; k++)
        {
            if (dt[k] > Bank.DacMaxDb * 1000)
                throw new ArgumentException($"DAC channel {k}: {dt[k] / 1000.0:F1} dB outside 0..{Bank.DacMaxDb}");
            if ((db[k] - dt[k]) / 1000.0 > maxGainDb)
                throw new ArgumentException($"DAC channel {k} would be {(db[k] - dt[k]) / 1000.0:F1} dB louder than stored (limit {maxGainDb:+0.0;-0.0} dB).");
            if (dt[k] != db[k])
                notes.Add($"DAC channel {k}: {PyJson.PyG(db[k] / 1000.0)} -> {PyJson.PyG(dt[k] / 1000.0)} dB attenuation");
        }
        var safe = dt.Zip(dc, Math.Max).ToArray();
        if (full || !safe.SequenceEqual(dc))
            steps.Add(new(safe.SequenceEqual(dt) ? "DAC levels" : "DAC levels, interim (quieter state)", DacFrame(safe)));
        for (int r = 0; r < 2; r++)
        {
            int a = r * 12;
            if (Changed(a, a + 12))
                steps.Add(new($"Routing {r + 1}", Ds2.Build(Ds2.CmdControl, new[] { RoutingCmds[r] }.Concat(st[a..(a + 12)]).ToArray())));
        }
        var recSteps = new List<LiveStep>();
        var flips = new List<int>();
        for (int i = 0; i < Bank.NRec; i++)
        {
            int off = Bank.HeaderLen + i * Bank.RecLen;
            if (skip.Contains(i)) continue;
            if (Changed(off + 1, off + Bank.RecLen))
            {
                var coeff = Check(i, off + 2);
                recSteps.Add(new($"Record {i}", RecordFrame(i, st[off + 1], coeff)));
                long dot = 0;
                for (int j = 0; j < 3; j++) dot += (long)S24.Read(sc, off + 2 + 3 * j) * S24.Read(st, off + 2 + 3 * j);
                if (dot < 0) flips.Add(i);
            }
            else if (st[off] != sb[off])
                notes.Add($"Record {i}: tag byte changed only (not sent to the DSP)");
        }
        if (flips.Count > 0)
        {
            // a sign jump on a running signal clicks: mute all DAC channels around it
            notes.Add("Polarity change (records " + string.Join(", ", flips) + "): muted while sending");
            recSteps.Insert(0, new("DAC mute (polarity change)", DacFrame(Enumerable.Repeat(MuteMdb, 12))));
            recSteps.Add(new("DAC levels restored", DacFrame(safe)));
        }
        steps.AddRange(recSteps);
        for (int i = 0; i < 6; i++)
        {
            int off = SumOffset + 15 * i;
            if (Changed(off, off + 15))
                steps.Add(new($"Sum path biquad {i}", Ds2.Build(Ds2.CmdControl, new[] { Sum, (byte)i }.Concat(Check(Bank.NRec + i, off)).ToArray())));
        }
        if (Changed(LimiterOffset, LimiterOffset + 15))
            steps.Add(new("Sum path limiter (unchecked)",
                Ds2.Build(Ds2.CmdControl, new[] { Sum, SumLimiter }.Concat(st[LimiterOffset..(LimiterOffset + 15)]).ToArray())));
        if (Changed(FlagsOffset, FlagsOffset + 12))
            steps.Add(new("Channel flags", Ds2.Build(Ds2.CmdControl, new[] { Flags }.Concat(st[FlagsOffset..(FlagsOffset + 12)]).ToArray())));
        if (!dt.SequenceEqual(safe))
            steps.Add(new("DAC levels", DacFrame(dt)));
        return new LivePlan(steps, notes);
    }

    /// <summary>Reads blocks 47..7D (command 08).</summary>
    public static CodingData DeviceBank(ILink link)
    {
        var o = new CodingData();
        for (int b = Bank.FirstBlock; b <= Bank.LastBlock; b++)
            o.Set(b, Ds2.Payload(link.Transact(Ds2.Build(Ds2.CmdReadBlock, (byte)b))));
        return o;
    }

    /// <summary>Ident, device bank = base, then the telegrams of the plan.</summary>
    public static void BankSend(ILink link, CodingData baseData, LivePlan plan, string label = "", Action<string>? log = null)
    {
        log ??= Console.WriteLine;
        CheckSession(link, log);
        var dev = Bank.Stream(DeviceBank(link));
        var sb = Bank.Stream(baseData)!;
        if (dev == null || !dev.AsSpan().SequenceEqual(sb))
        {
            var diff = Enumerable.Range(0, sb.Length).Where(k => dev == null || dev[k] != sb[k]).ToList();
            throw new InvalidOperationException($"Device bank differs from {(label == "" ? "the bank" : label)} " +
                $"({diff.Count} bytes, first at {(diff.Count > 0 ? diff[0].ToString() : "?")}). Read the current bank first.");
        }
        log($"Device bank = {(label == "" ? "bank" : label)}; return path secured");
        Log($"BANK {link.Port} {plan.Steps.Count} telegrams");
        SendSteps(link, plan.Steps, log, "return: resend the stored bank.");
    }

    /// <summary>Sends steps in order; each must be acknowledged with A0. Length limit checked first.</summary>
    public static void SendSteps(ILink link, IReadOnlyList<LiveStep> steps, Action<string> log,
                                 string onError = "reload or restart restores the stored state.")
    {
        foreach (var s in steps) Ds2.CheckFrameLength(s.Frame, s.Text);
        for (int n = 1; n <= steps.Count; n++)
        {
            var (text, frame) = (steps[n - 1].Text, steps[n - 1].Frame);
            Log($"SEND {text}: {Hex.Of(frame, "")}");
            byte[] resp;
            try { resp = link.Transact(frame); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log($"ERROR {e.Message}");
                throw new InvalidOperationException($"{text}: {e.Message}. Sent {n - 1} of {steps.Count}; {onError}");
            }
            Log($"ANSWER {Hex.Of(resp)}");
            log($"  {n}/{steps.Count} {text}: {Hex.Upper(resp)}");
        }
    }
}
