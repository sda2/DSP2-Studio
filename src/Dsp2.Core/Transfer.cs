using System.Text;
using System.Text.Json.Nodes;

namespace Dsp2.Core;

public sealed record TransferPlan(List<LiveStep> Live, List<string> Notes, List<int> Blocks, List<string> Restart, string? LiveError)
{
    /// <summary>One-paragraph summary for confirmation dialogs.</summary>
    public string Describe()
    {
        var lines = new List<string>
        {
            $"{Blocks.Count} block(s) differ from the stored state" +
            (Blocks.Count > 0 ? ": " + string.Join(' ', Blocks.Take(16).Select(n => n.ToString("X2"))) : ""),
            Restart.Count > 0 ? "Restart required (no live path): " + string.Join("; ", Restart.Take(6))
                              : $"Applied live, no restart: {Live.Count} telegram(s)",
        };
        return string.Join('\n', lines);
    }
}

/// <summary>Unified parameter transfer: live into DSP RAM, store into EEPROM, apply mode.
/// live = telegrams moving the running DSP to the target (RAM only); blocks = blocks that differ from
/// the stored EEPROM state (09 + read-back); restart = parts without live path (need 1C 00).</summary>
public static class Transfer
{
    static readonly HashSet<int> BankBlocks = Enumerable.Range(Bank.FirstBlock, Bank.LastBlock - Bank.FirstBlock + 1).ToHashSet();

    static CodingData WithRecords(CodingData target, CodingData source, IEnumerable<int> records)
    {
        var o = target.Clone();
        var src = Bank.Stream(source)!;
        foreach (int r in records)
        {
            int off = Bank.HeaderLen + Bank.RecLen * r;
            Bank.Poke(o, off, src.AsSpan(off, Bank.RecLen));
        }
        return o;
    }

    static bool OnlyByte(byte[] a, byte[] b, int i)
        => a.Length == b.Length && Enumerable.Range(0, a.Length).All(k => k == i || a[k] == b[k]);

    /// <summary>Transfer plan from stored (EEPROM) and live (DSP RAM, null = stored) to target.</summary>
    public static TransferPlan Plan(IReadOnlySet<string> features, CodingData stored, CodingData target, CodingData? live = null,
                                    double fs = Biquad.FsDefault, double maxGainDb = Core.Live.MaxGainDb, bool limiter = false, bool full = false)
    {
        var cur = live ?? stored;
        var steps = new List<LiveStep>();
        var notes = new List<string>();
        var restart = new List<string>();
        string? liveError = null;
        var covered = new HashSet<int>();
        bool delay = features.Contains("delay2");
        bool haveBank = new[] { stored, target, cur }.All(b => Bank.Stream(b) != null);

        if (delay && DelayMod.State(target).Marked)
        {
            try { DelayMod.Validate(target); }
            catch (ArgumentException e) { throw new ArgumentException($"Delay parameters: {e.Message}"); }
        }
        if (haveBank && features.Contains("live_bank"))
        {
            int[] reserved = delay ? DelayMod.ReservedRecords : [];
            var tBank = WithRecords(target, cur, reserved);
            try
            {
                var bp = Core.Live.BankPlan(stored, tBank, cur, fs, maxGainDb, limiter, full, reserved);
                steps.AddRange(bp.Steps);
                notes.AddRange(bp.Notes);
                covered.UnionWith(BankBlocks);
            }
            catch (ArgumentException e)
            {
                liveError = $"filter bank: {e.Message}";
                restart.Add(liveError);
            }
        }
        if (delay && haveBank && features.Contains("raw_host"))
        {
            var ts = DelayMod.State(target);
            if (ts.Complete)
            {
                DelayState? cs = full ? null : DelayMod.State(cur);
                steps.AddRange(DelayMod.Frames(cs is { Complete: true } ? cs : null, ts, Bank.DacMdb(Bank.Stream(target)!)));
                covered.UnionWith(DelayMod.Internal);
            }
        }
        var changed = target.Numbers.Where(n => !(stored.Get(n) ?? []).AsSpan().SequenceEqual(target[n])).Order().ToList();
        foreach (int n in changed)
        {
            if (covered.Contains(n)) continue;
            if (n == 0x45 && delay && stored.Get(n) is { } s45 && OnlyByte(s45, target[n], 5))
            {
                covered.Add(n);       // 45:05 legacy rear delay, bypassed by the mod
                continue;
            }
            restart.Add($"block {n:X2}");
        }
        return new TransferPlan(steps, notes, changed, restart, liveError);
    }

    /// <summary>Refuses mod parameters on a firmware without the matching feature.</summary>
    public static void CheckDevice(IReadOnlySet<string> features, CodingData target)
    {
        if (DelayMod.State(target).Marked && !features.Contains("delay2"))
            throw new InvalidOperationException("The data contain delay-mod parameters, but the connected firmware has " +
                                                "no two-stage delay. Nothing written.");
    }

    /// <summary>Blocks 00..3F are written with a 37-byte K-Bus frame (3F 23 6A 09 n + 31 bytes + XOR; the
    /// 09 handler 3E:4E35 insists on that length). The rx_guard of mod 0.2 drops every K-Bus frame over 36 bytes
    /// unanswered, so such a write can never succeed there.</summary>
    public static void CheckFrames(IReadOnlySet<string> features, CodingData changes)
    {
        if (!features.Contains("rx_guard") || features.Contains("write37")) return;
        var internalBlocks = changes.Numbers.Where(n => n < 0x40).ToList();
        if (internalBlocks.Count > 0)
            throw new InvalidOperationException(
                "Blocks " + string.Join(", ", internalBlocks.Select(n => n.ToString("X2"))) + " lie in the MCU EEPROM and need a " +
                "37-byte K-Bus frame. The firmware's rx_guard (mod 0.2; fixed in 0.3) drops frames over 36 bytes without an answer, " +
                "so they cannot be written with this firmware. Nothing written.\n\n" +
                "Delay values still apply live (Send live); they are lost at the next restart.");
    }

    /// <summary>Live steps only if the device still stores `stored` (bank 47..7D, delay blocks 12/13).</summary>
    public static void SendChecked(ILink link, CodingData stored, IReadOnlyList<LiveStep> steps, Action<string> log)
    {
        var dev = Core.Live.DeviceBank(link);
        var a = Bank.Stream(dev);
        var b = Bank.Stream(stored);
        if (a == null || b == null || !a.AsSpan().SequenceEqual(b))
            throw new InvalidOperationException("Device bank differs from the loaded bank. Read the device first.");
        if (steps.Any(s => s.Text.StartsWith("Delay")))
            foreach (int blk in DelayMod.Internal)
                if (stored.Get(blk) is { } want &&
                    !Ds2.Payload(link.Transact(Ds2.Build(Ds2.CmdReadBlock, (byte)blk))).AsSpan().SequenceEqual(want))
                    throw new InvalidOperationException($"Device block {blk:X2} differs from the loaded data. Read the device first.");
        log("Device = loaded state; return path secured.");
        Core.Live.Log($"LIVE {link.Port} {steps.Count} telegrams");
        Core.Live.SendSteps(link, steps, log);
    }

    /// <summary>Writes the plan's blocks (read-back), then applies live or restarts.
    /// Returns "live", "restart" or null (nothing to do).</summary>
    public static string? Store(ILink link, CodingData target, TransferPlan p, DeviceBackup backup, JsonObject info,
                                Action<string> log, Action<int, int>? progress = null,
                                IReadOnlySet<string>? features = null)
    {
        backup.Ensure(link, info, log);
        var changes = backup.Changes(link, target.Subset(p.Blocks), log);
        if (features != null) CheckFrames(features, changes);
        if (changes.Count == 0 && !backup.Pending)
        {
            log("No changed blocks; nothing written.");
            return null;
        }
        if (changes.Count > 0)
        {
            backup.MarkPending();
            Device.WriteAll(link, changes, true, log, progress);
            backup.Update(changes);
        }
        // a 37-byte frame (blocks 00..3F) overwrites MCU RAM $1AF, as during BMW coding: always reset afterwards
        bool wrote37 = changes.Numbers.Any(n => n < 0x40);
        if (p.Restart.Count > 0 || wrote37)
        {
            backup.FinishIfPending(link, log);
            log("Stored; device restarted (1C 00) to apply: " +
                (p.Restart.Count > 0 ? string.Join("; ", p.Restart.Take(6)) : "MCU EEPROM blocks written (37-byte frames)"));
            return "restart";
        }
        backup.FinishIfPending(link, log, reset: false);
        if (p.Live.Count > 0) Core.Live.SendSteps(link, p.Live, log);
        log("Stored and applied live; no restart.");
        return "live";
    }
}

/// <summary>Device-side coding state for one Studio session, independent of the editor: a full coding
/// read once per device and connection (saved as JSON) and the coding marker hand-shake after writes.</summary>
public sealed class DeviceBackup(string folder)
{
    readonly HashSet<string> _pendingFinish = new();
    public string? Key { get; private set; }
    public CodingData Blocks { get; private set; } = new();
    public string Folder { get; } = folder;

    public void Clear()
    {
        Key = null;
        Blocks = new CodingData();
    }

    public bool Pending => Key != null && _pendingFinish.Contains(Key);
    public void MarkPending() { if (Key != null) _pendingFinish.Add(Key); }

    public CodingData Ensure(ILink link, JsonObject info, Action<string> log, Action<int, int>? progress = null)
    {
        string key = link.Key + "|" + info.Str("raw");
        if (Key == key) return Blocks;
        Clear();
        var wanted = Ds2.ParseRanges(CodingFiles.DefaultBlocks);
        var (blocks, failed) = Device.ReadAll(link, wanted, log: log, progress: progress);
        if (failed.Count > 0 || !blocks.Numbers.ToHashSet().SetEquals(wanted) ||
            blocks.Blocks.Any(kv => kv.Value.Length != (kv.Key < 0x40 ? 31 : 16)))
            throw new InvalidOperationException("Device backup incomplete. Read the device again.");
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, DateTime.Now.ToString("'studio_'yyyyMMdd_HHmmss_ffffff'.json'"));
        var bj = new JsonObject();
        foreach (var (n, d) in blocks.Blocks) bj[n.ToString("X2")] = Hex.Of(d);
        using (var f = new FileStream(path, FileMode.CreateNew))
        {
            var text = PyJson.Dumps(new JsonObject { ["info"] = info.DeepClone(), ["blocks"] = bj }, 1, true);
            f.Write(new UTF8Encoding(false).GetBytes(TextFile.Crlf(text)));
        }
        Key = key;
        Blocks = blocks.Clone();
        log($"Device backup saved: {path}");
        return Blocks;
    }

    /// <summary>Blocks to write; the device must still hold the backed-up content.</summary>
    public CodingData Changes(ILink link, CodingData target, Action<string> log)
    {
        var changes = target.Subset(target.Numbers.Where(n => !Blocks.SameBlock(target, n)));
        changes.Info = null;
        if (changes.Count > 0)
        {
            var (actual, failed) = Device.ReadAll(link, changes.Numbers.ToList(), log: log);
            if (failed.Count > 0 || changes.Numbers.Any(n => !actual.Contains(n) || !actual.SameBlock(Blocks, n)))
                throw new InvalidOperationException("Device content differs from the backup. Read the device again.");
        }
        return changes;
    }

    public void Update(CodingData changes)
    {
        foreach (var (n, d) in changes.Blocks) Blocks.Set(n, d);
    }

    /// <summary>Coding marker hand-shake after writes; reset only if requested.</summary>
    public bool FinishIfPending(ILink link, Action<string> log, bool reset = true)
    {
        if (Key == null || !_pendingFinish.Contains(Key)) return false;
        log("Completing coding sequence" + (reset ? " with reset." : " without reset."));
        Device.Finish(link, log, reset);
        _pendingFinish.Remove(Key);
        return true;
    }
}
