namespace Dsp2.Core;

/// <summary>Simple per-output operations for the Studio V2 overview: input selection, moving biquads
/// between chains (drag and drop) and free records. Builds only on the routing primitives of
/// <see cref="Bank"/>: each record reads one pool index, an output plays one chain end.</summary>
public static class Mixer
{
    /// <summary>Selectable inputs (pool index, short label, description).</summary>
    public static readonly (int Pool, string Short, string Name)[] Inputs =
    [
        (52, "FL", "Front left (rx0)"), (53, "FR", "Front right (rx1)"),
        (54, "RL", "Rear left (rx2)"), (55, "RR", "Rear right (rx3)"),
        (56, "BL", "Bass left (sum0, bass path)"), (57, "BR", "Bass right (sum1, bass path)"),
    ];

    /// <summary>Input pool (52..58) output k plays, or -1 for a loop.</summary>
    public static int InputOf(CodingData cd, int k)
    {
        var s = Bank.SignalGraph(cd)[k].Source;
        return s.Kind == SourceKind.Loop ? -1 : s.Root;
    }

    /// <summary>Makes output k play input pool p (52..58). A channel used by this output only is
    /// re-pointed in routing 1; otherwise the first record of the chain (or the chain end) reads p.</summary>
    public static void SetInput(CodingData cd, int k, int p)
    {
        if (p < 52 || p > Bank.PoolZero) throw new ArgumentException("Input pool 52..58 expected.");
        var g = Bank.SignalGraph(cd);
        var o = g[k];
        if (o.Source.Kind == SourceKind.Loop) throw new ArgumentException($"Output {k} is in a routing loop; fix it in Expert › Routing.");
        if (o.Source.Kind == SourceKind.Channel)
        {
            int ch = o.Source.Pool;
            var slots = Bank.Routing(cd)!.Value.Slots;
            bool shared = g.Any(x => x.Output != k && x.Source.Kind == SourceKind.Channel && x.Source.Pool == ch)
                          || Enumerable.Range(0, Bank.NRec).Any(n => slots[n] == ch && (o.Chain.Count == 0 || n != o.Chain[0]));
            if (!shared)
            {
                Bank.Poke(cd, ch, [(byte)p]);              // routing 1: channel ch <- pool p
                return;
            }
        }
        if (o.Chain.Count > 0)
        {
            int first = o.Chain[0];
            if (Bank.RecordOutputs(cd)[first].Count > 1)
                throw new ArgumentException($"bq{first} feeds several outputs; change the input in Expert › Routing.");
            Bank.SetRecordSource(cd, first, p);
        }
        else Bank.SetOutputSource(cd, k, p);
    }

    /// <summary>Free records (on no path, read by nothing); records reserved by the delay mod excluded.</summary>
    public static List<int> Free(CodingData cd, IEnumerable<int>? reserved = null)
    {
        var r = (reserved ?? []).ToHashSet();
        return Bank.FreeRecords(cd).Where(n => !r.Contains(n)).ToList();
    }

    /// <summary>Null if record n can be moved; otherwise the reason (shared by several outputs, branch).</summary>
    public static string? WhyFixed(CodingData cd, int n)
    {
        if (n < 0 || n >= Bank.NRec) return "Bass path filters have a fixed place.";
        var owners = Bank.RecordOutputs(cd)[n];
        if (owners.Count > 1) return $"bq{n} feeds outputs {string.Join(", ", owners)}; split it in Expert › Routing first.";
        var (recs, outs) = Bank.RecordReaders(cd, n);
        if (recs.Count + outs.Count > 1) return $"bq{n} branches to several readers; edit it in Expert › Routing.";
        return null;
    }

    /// <summary>Inserts the unhooked record n into the chain of output k before position index
    /// (0 = right after the input, chain length = at the end).</summary>
    public static void Insert(CodingData cd, int k, int n, int index)
    {
        var chain = Bank.SignalGraph(cd)[k].Chain;
        if (index >= chain.Count) { Bank.AppendRecord(cd, k, n); return; }
        int next = chain[Math.Max(index, 0)];
        int src = Bank.Routing(cd)!.Value.Slots[next];
        Bank.SetRecordSource(cd, n, src);
        Bank.SetRecordSource(cd, next, 12 + n);
    }

    /// <summary>Moves record n to gap <paramref name="index"/> of output k's current chain (free records
    /// are added). Returns false if nothing changed.</summary>
    public static bool Move(CodingData cd, int n, int k, int index)
    {
        if (WhyFixed(cd, n) is { } why) throw new ArgumentException(why);
        var chain = Bank.SignalGraph(cd)[k].Chain;
        int i = chain.ToList().IndexOf(n);
        if (i >= 0)
        {
            if (index == i || index == i + 1) return false;
            if (index > i) index--;
        }
        Bank.UnhookRecord(cd, n);
        Insert(cd, k, n, index);
        return true;
    }

    /// <summary>Takes record n out of its chain; its coefficients stay (it becomes a free record).</summary>
    public static void Remove(CodingData cd, int n)
    {
        if (WhyFixed(cd, n) is { } why) throw new ArgumentException(why);
        Bank.UnhookRecord(cd, n);
    }

    /// <summary>Flips the polarity of output k: negates the numerator of the last record that lies on this
    /// output only (magnitude unchanged, phase +180°). Calling it twice restores the polarity.
    /// Returns the record.</summary>
    /// <summary>True if output k has a record of its own (only it reads the record) that Invert could flip.</summary>
    public static bool CanInvert(CodingData cd, int k)
    {
        var owners = Bank.RecordOutputs(cd);
        return Bank.SignalGraph(cd)[k].Chain.Any(n =>
        {
            if (!(owners[n].Count == 1 && owners[n][0] == k)) return false;
            var raw = Bank.Peek(cd, Bank.RecordCoeffOffset(n), 9);
            var v = Enumerable.Range(0, 3).Select(j => S24.Read(raw, 3 * j)).ToArray();
            return !v.All(x => x == 0) && !v.Contains(-0x800000);
        });
    }

    /// <summary>Appends a free record as a neutral stage (pass-through) to output k, so mute and invert get a
    /// filter of their own on outputs that only play a shared path (e.g. the subwoofers on the bass path).</summary>
    public static int AddOwnStage(CodingData cd, int k, IEnumerable<int>? reserved = null)
    {
        if (Bank.SignalGraph(cd)[k].Source.IsNull) throw new ArgumentException($"Output {k} plays no source.");
        var free = Free(cd, reserved);
        if (free.Count == 0) throw new ArgumentException("No free biquad left. Remove a filter from another output first.");
        int n = free[0];
        Bank.SetFilterCoefficients(cd, n, Coeffs.Unity);
        Bank.AppendRecord(cd, k, n);
        return n;
    }

    /// <summary>True if output k plays with flipped polarity (odd number of polarity-flipping biquads in its path).</summary>
    public static bool IsInverted(CodingData cd, int k)
        => Bank.OutputChainCoeffs(cd, k).Count(c => Biquad.FlipsPolarity(Biquad.Analyse(c), c)) % 2 == 1;

    public static int Invert(CodingData cd, int k)
    {
        var owners = Bank.RecordOutputs(cd);
        var chain = Bank.SignalGraph(cd)[k].Chain.Reverse().ToList();
        // undo first: an own record that already flips the polarity gets its sign back
        int? flipped = chain.Cast<int?>().FirstOrDefault(n => owners[n!.Value].Count == 1 && owners[n.Value][0] == k &&
                                                              Biquad.FlipsPolarity(Biquad.Analyse(Bank.FilterCoeffs(cd, n.Value)), Bank.FilterCoeffs(cd, n.Value)));
        if (flipped is int f) chain = [f];
        foreach (int n in chain)
        {
            if (!(owners[n].Count == 1 && owners[n][0] == k)) continue;
            int off = Bank.RecordCoeffOffset(n);
            var raw = Bank.Peek(cd, off, 9);
            var v = Enumerable.Range(0, 3).Select(j => S24.Read(raw, 3 * j)).ToArray();
            if (v.All(x => x == 0) || v.Contains(-0x800000)) continue;
            Bank.Poke(cd, off, Biquad.ToQ21Bytes(v.Select(x => -x)));
            return n;
        }
        throw new ArgumentException($"Output {k} has no filter of its own whose sign can be flipped.");
    }

    /// <summary>Stereo partner of output k (0/1, 2/3, … 10/11: even = left, odd = right).</summary>
    public static int Partner(int k) => k ^ 1;

    /// <summary>Records only output k plays (its own filters).</summary>
    static bool Own(List<int>[] owners, int n, int k) => owners[n].Count == 1 && owners[n][0] == k;

    /// <summary>Null if the filters of output <paramref name="from"/> can be copied onto <paramref name="to"/>,
    /// otherwise the reason. Counts the free biquads (the target's own ones become free first).</summary>
    public static string? WhyNoCopy(CodingData cd, int from, int to, IEnumerable<int>? reserved = null)
    {
        if (from == to) return "Source and target are the same output.";
        var g = Bank.SignalGraph(cd);
        foreach (int k in new[] { from, to })
            if (g[k].Source.Kind == SourceKind.Loop) return $"Output {k} is in a routing loop; fix it in Expert › Routing.";
        if (g[from].Source.IsNull) return $"Output {from} plays no source.";
        if (g[to].Source.IsNull) return $"Output {to} plays no source; choose its input first.";
        if (g[from].Source.IsSum != g[to].Source.IsSum)
            return "One output plays the bass path, the other does not; their filters cannot be matched.";
        var owners = Bank.RecordOutputs(cd);
        var src = g[from].Chain; var dst = g[to].Chain;
        var srcShared = src.Where(n => !Own(owners, n, from)).ToList();
        var dstShared = dst.Where(n => !Own(owners, n, to)).ToList();
        if (!srcShared.SequenceEqual(dstShared) || !src.Take(srcShared.Count).SequenceEqual(srcShared) || !dst.Take(dstShared.Count).SequenceEqual(dstShared))
            return "The two outputs share filters with other outputs in different ways; split them in Expert › Routing first.";
        foreach (int n in dst.Where(n => Own(owners, n, to)))
            if (WhyFixed(cd, n) is { } why) return why;
        int need = src.Count(n => Own(owners, n, from));
        int have = Free(cd, reserved).Count + dst.Count(n => Own(owners, n, to));
        if (need > have) return $"Needs {need} biquads, only {have} available (free + the target's own). Remove filters elsewhere first.";
        return null;
    }

    /// <summary>Makes the filters of output <paramref name="to"/> equal to those of <paramref name="from"/>: the target's
    /// own records are taken out (they become free), then the source's own records are copied bit for bit, in the same
    /// order, into free records appended to the target. Shared records (bass path) stay as they are. Includes mute and
    /// polarity, since both live in the coefficients. Returns the new records of the target.</summary>
    public static List<int> CopyFilters(CodingData cd, int from, int to, IEnumerable<int>? reserved = null)
    {
        if (WhyNoCopy(cd, from, to, reserved) is { } why) throw new ArgumentException(why);
        var res = (reserved ?? []).ToList();
        var owners = Bank.RecordOutputs(cd);
        var srcOwn = Bank.SignalGraph(cd)[from].Chain.Where(n => Own(owners, n, from)).ToList();
        foreach (int n in Bank.SignalGraph(cd)[to].Chain.Where(n => Own(owners, n, to)).ToList()) Remove(cd, n);
        var free = Free(cd, res);
        var made = new List<int>();
        for (int i = 0; i < srcOwn.Count; i++)
        {
            int m = free[i];
            Bank.Poke(cd, Bank.RecordCoeffOffset(m), Bank.Peek(cd, Bank.RecordCoeffOffset(srcOwn[i]), Bank.RecLen - 2));   // b0 b1 b2 a1 a2
            Bank.AppendRecord(cd, to, m);
            made.Add(m);
        }
        return made;
    }

    /// <summary>Copies the converter level (DAC attenuation, raw) of output from onto output to.</summary>
    public static void CopyLevel(CodingData cd, int from, int to)
        => Bank.Poke(cd, Bank.LevelBase + 2 * to, Bank.Peek(cd, Bank.LevelBase + 2 * from, 2));

    /// <summary>Takes a free record, sets a neutral peak EQ (1 kHz, Q 1, 0 dB) and appends it to output k.</summary>
    public static int AddEq(CodingData cd, int k, IEnumerable<int>? reserved = null, double fs = Biquad.FsDefault)
    {
        var free = Free(cd, reserved);
        if (free.Count == 0) throw new ArgumentException("No free biquad left. Remove a filter from another output first.");
        int n = free[0];
        Bank.SetFilterCoefficients(cd, n, Biquad.Design(FilterType.PeakEq, 1000, 1.0, 0, fs));
        Bank.AppendRecord(cd, k, n);
        return n;
    }
}
