using System.Text.Json.Nodes;

namespace Dsp2.Core;

public sealed record Fault(int Code, int Status, bool Active, int Count, string Text);
public sealed record Protection(string Raw, int Ch2, int Ch3, int End2, int Step1, int Step2, int End3, int Lim3, int Cutoff, string State);
public sealed record SwIdent(string Raw, int B4000, int B4003, int B4004, string DspId, string B4001_4002);
public sealed record LevelReport(List<string> Raw, int[] Sum, Dictionary<string, int> State, List<(string Name, int[] Values)> Rows);

/// <summary>Requests to the running application: ident, block read/write, coding marker,
/// memory read (06), info (1B), fault memory (04).</summary>
public static class Device
{
    public const int InfoSw = 0x11, InfoProtect = 0x13, InfoValues = 0x01, InfoLevel = 0x14, InfoLen = 7;
    public const int ProtectCutoff = 0xC3;
    public const int IdentFlash = 0x4005;   // SW, DI, CI (3E:4005-4007)
    public const int FaultBlock = 0x10, FaultStart = 10;

    public static readonly Dictionary<int, string> FaultText = new()
    {
        [0x01] = "DSP 1 not responding (PT0)", [0x02] = "DSP 2 not responding (PT1)",
        [0x03] = "Self-test: DSP check failed", [0x04] = "Flash checksum wrong",
        [0x05] = "Checksum internal EEPROM", [0x06] = "Checksum SPI EEPROM (areas 1/2)",
        [0x07] = "Checksum SPI EEPROM (areas 3/4)", [0x08] = "AK4112B (S/PDIF receiver) answers wrong",
        [0x09] = "Channel 2 above step 1 (temperature?)", [0x10] = "Channel 2 above step 2 (temperature?)",
        [0x11] = "Channel 3 above threshold (temperature?)", [0x12] = "Test sequence: channel 0 too high",
        [0x13] = "Test sequence: channel 1 too high",
    };

    public static readonly string[] ValueNames =
    [
        "Surround/EQ state (0: $2FB bit 7 or $301 = 1)",
        "effective volume (table + level adaptation - reserve - GAL + $2A7)",
        "$2FF", "$31C", "$315 (raw value class $40/$80?)", "$314 (raw value class $40/$80?)",
        "$319", "$316", "$4AA + 1 (GAL related?)",
    ];

    static readonly (string Name, int Set, int Start)[] LevelRows =
    [
        ("Treble $C0", 1, 0), ("Bass $60", 1, 7), ("EQ $B0", 1, 14),
        ("internal $D0", 2, 0), ("internal $F0", 2, 7), ("Loudness $20", 2, 14),
    ];

    public static JsonObject DecodeIdent(byte[] d)
    {
        var info = new JsonObject { ["raw"] = Hex.Of(d) };
        if (d.Length >= 12)
        {
            string digits = $"{d[0] & 0x0F}{d[1]:X2}{d[2]:X2}{d[3]:X2}";
            info["sachnummer"] = $"{digits[0]}.{digits[1..4]}.{digits[4..7]}";
            info["hw"] = d[4].ToString("X2");
            info["sw"] = d[5].ToString("X2");
            info["di"] = d[6].ToString("X2");
            info["bi"] = d[7].ToString("X2");
            info["ci"] = d[11].ToString("X2");
            info["feld_8_10"] = Hex.Of(d.AsSpan(8, 3));
        }
        return info;
    }

    public static JsonObject Identify(ILink link) => DecodeIdent(Ds2.Payload(link.Transact(Ds2.Build(Ds2.CmdIdent))));

    public static string? Str(this JsonObject? info, string key) => info?[key]?.ToString();

    /// <summary>Reads n (1..33) bytes from CPU address addr via command 06 (page 0 = fixed windows).</summary>
    public static byte[] ReadMem(ILink link, int addr, int n, int page = 0, int mode = 1)
    {
        if (n < 1 || n > Ds2.MemMax) throw new ArgumentException($"Count 1..{Ds2.MemMax}");
        var d = Ds2.Payload(link.Transact(Ds2.Build(Ds2.CmdReadMem, (byte)mode, (byte)page, (byte)(addr >> 8), (byte)addr, (byte)n)));
        if (d.Length != n) throw new InvalidDataException($"{d.Length} instead of {n} bytes received: {Hex.Of(d)}");
        return d;
    }

    public static byte[] InfoFrame(int sub) => Ds2.Build(Ds2.CmdInfo, (byte)sub);

    public static byte[] ReadInfo(ILink link, int sub)
    {
        var d = Ds2.Payload(link.Transact(InfoFrame(sub)));
        if (d.Length != InfoLen) throw new InvalidDataException($"1B {sub:X2}: {d.Length} instead of {InfoLen} bytes received: {Hex.Of(d)}");
        return d;
    }

    public static int ReadValue(ILink link, int sel)
    {
        if (sel < 0 || sel >= ValueNames.Length) throw new ArgumentException($"Selection 0..{ValueNames.Length - 1}");
        var d = Ds2.Payload(link.Transact(Ds2.Build(Ds2.CmdInfo, InfoValues, (byte)sel)));
        if (d.Length != 4) throw new InvalidDataException($"1B 01 {sel:X2}: {d.Length} instead of 4 bytes received: {Hex.Of(d)}");
        return d[0];
    }

    public static List<byte[]> ReadLevel(ILink link)
    {
        var o = new List<byte[]>();
        for (int set = 0; set < 3; set++)
        {
            var d = Ds2.Payload(link.Transact(Ds2.Build(Ds2.CmdInfo, InfoLevel, (byte)set)));
            if (d.Length != 21) throw new InvalidDataException($"1B 14 {set}: {d.Length} instead of 21 bytes received: {Hex.Of(d)}");
            o.Add(d);
        }
        return o;
    }

    static int Sb(byte v) => (v & 0x80) != 0 ? v - 256 : v;

    /// <summary>Rows per tone control (7 points, signed, probably dB x 10) and the sum per point.</summary>
    public static LevelReport DecodeLevel(List<byte[]> sets)
    {
        var s0 = sets[0];
        var rows = LevelRows.Select(r => (r.Name, sets[r.Set].Skip(r.Start).Take(7).Select(Sb).ToArray())).ToList();
        var state = new Dictionary<string, int>
        {
            ["b2fe"] = s0[0], ["volume"] = s0[1], ["table"] = s0[2], ["b2a4"] = s0[3], ["b2ae"] = s0[4],
            ["b2a8"] = s0[5], ["b2b0"] = s0[6], ["b4ae"] = s0[7], ["b2aa"] = s0[8], ["b4ac"] = s0[9],
        };
        return new LevelReport(sets.Select(x => Hex.Of(x)).ToList(), s0[10..17].Select(Sb).ToArray(), state, rows);
    }

    public static string LevelText(LevelReport r)
    {
        var lines = new List<string> { "Level (1B 14): sum per point " + string.Join(' ', r.Sum.Select(v => v.ToString("+0;-0;+0"))) };
        foreach (var (name, vals) in r.Rows)
            lines.Add($"  {name,-13} " + string.Join(' ', vals.Select(v => v.ToString("+0;-0;+0").PadLeft(4))));
        var s = r.State;
        lines.Add($"  Volume step {s["volume"]}, table value {s["table"]}, $2FE {s["b2fe"]:X2}, $2A4 {s["b2a4"]}, " +
                  $"$2A8 {s["b2a8"]}, $2AA {s["b2aa"]}, $2AE {s["b2ae"]}, $2B0 {s["b2b0"]}, $4AC {s["b4ac"]}, $4AE {s["b4ae"]}");
        return string.Join('\n', lines);
    }

    public static SwIdent DecodeSwIdent(byte[] d)
        => new(Hex.Of(d), d[0], d[1], d[2], Hex.Of(d.AsSpan(3, 2)), Hex.Of(d.AsSpan(5, 2)));

    public static Protection DecodeProtection(byte[] d)
    {
        int end2 = d[0], step1 = d[1], step2 = d[2], ch2 = d[3], end3 = d[4], lim3 = d[5], ch3 = d[6];
        string state = ch2 >= ProtectCutoff ? "Cut-off (channel 2 >= $C3)"
            : ch2 >= step2 ? "Step 2 (channel 2)"
            : ch2 >= step1 ? "Step 1 (channel 2)"
            : ch3 >= lim3 ? "Channel 3 threshold reached"
            : "No protection active";
        return new Protection(Hex.Of(d), ch2, ch3, end2, step1, step2, end3, lim3, ProtectCutoff, state);
    }

    public static byte[] FaultFrame(int mode = 1) => Ds2.Build(Ds2.CmdFaults, (byte)mode);

    public static Fault FaultEntry(int code, int status)
        => new(code, status, (status & 0x20) != 0, status & 0x1F, FaultText.GetValueOrDefault(code, "unknown"));

    public static List<Fault> DecodeFaults(byte[] d)
    {
        if (d.Length == 0 || d.Length != 1 + 2 * d[0])
            throw new InvalidDataException($"Fault memory: unexpected length {d.Length}: {Hex.Of(d)}");
        return Enumerable.Range(0, d[0]).Select(k => FaultEntry(d[1 + 2 * k], d[2 + 2 * k])).ToList();
    }

    /// <summary>30 bytes from $3200 (e.g. internal EEPROM image from offset $200).</summary>
    public static List<Fault> FaultsFromMemory(ReadOnlySpan<byte> raw)
    {
        var o = new List<Fault>();
        for (int i = 0; i + 1 < Math.Min(30, raw.Length); i += 2)
            if (raw[i + 1] is not (0 or 0xFF)) o.Add(FaultEntry(raw[i], raw[i + 1]));
        return o;
    }

    /// <summary>Fault memory from a coding backup (blocks 10/11), null if they are missing.</summary>
    public static List<Fault>? FaultsFromBlocks(CodingData cd)
    {
        var a = cd.Get(FaultBlock);
        var b = cd.Get(FaultBlock + 1);
        if (a == null || b == null || a.Length != 31 || b.Length != 31) return null;
        return FaultsFromMemory(a[FaultStart..].Concat(b).Take(30).ToArray());
    }

    public static List<Fault> ReadFaults(ILink link) => DecodeFaults(Ds2.Payload(link.Transact(FaultFrame(1))));

    public static string FaultCrcHint(IEnumerable<Fault> faults)
        => faults.Any(f => f.Code == 0x04)
            ? "Code 04: the device flash checksum fails (device muted, amplifiers off)."
            : "No code 04: the device flash checksum is OK.";

    // ---------------------------------------------------------- coding session --

    public static (CodingData Blocks, List<(int Block, string Error)> Failed) ReadAll(
        ILink link, IEnumerable<int> wanted, int retries = 2, Action<string>? log = null, Action<int, int>? progress = null)
    {
        var w = wanted.ToList();
        var cd = new CodingData();
        var failed = new List<(int, string)>();
        for (int i = 0; i < w.Count; i++)
        {
            int n = w[i];
            for (int attempt = 0; attempt <= retries; attempt++)
            {
                try
                {
                    var d = Ds2.Payload(link.Transact(Ds2.Build(Ds2.CmdReadBlock, (byte)n)));
                    cd.Set(n, d);
                    log?.Invoke($"Block {n:X2}: {d.Length,2} bytes  " + string.Join(' ', d.Select(b => b.ToString("X2"))));
                    break;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    if (attempt == retries) failed.Add((n, e.Message));
                }
            }
            progress?.Invoke(i + 1, w.Count);
        }
        return (cd, failed);
    }

    /// <summary>Answer window for a block write (the EEPROM is programmed before the answer).</summary>
    public static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(3);

    public static List<int> WriteAll(ILink link, CodingData cd, bool verify = true, Action<string>? log = null,
                                     Action<int, int>? progress = null)
    {
        var order = cd.Numbers.ToList();
        for (int i = 0; i < order.Count; i++)
        {
            int n = order[i];
            var data = cd[n];
            var frame = Ds2.Build(Ds2.CmdWriteBlock, new[] { (byte)n }.Concat(data).ToArray());
            bool answered = true;
            try { link.Transact(frame, WriteTimeout); }
            catch (Ds2TimeoutException e)
            {
                // a lost answer is not a failed write: the read-back decides
                answered = false;
                log?.Invoke($"Block {n:X2}: no answer to the write ({e.Message}, {frame.Length}-byte frame); reading back");
            }
            if (verify || !answered)
            {
                byte[] got;
                try { got = Ds2.Payload(link.Transact(Ds2.Build(Ds2.CmdReadBlock, (byte)n))); }
                catch (Ds2TimeoutException e) when (!answered)
                {
                    throw new Ds2TimeoutException($"Block {n:X2}: no answer to the write ({frame.Length}-byte frame) " +
                                                  $"and none to the read-back ({e.Message}).");
                }
                if (!got.AsSpan().SequenceEqual(data))
                    throw new InvalidOperationException(answered
                        ? $"Block {n:X2} differs after writing!\n  expected: {Hex.Of(data)}\n  read    : {Hex.Of(got)}"
                        : $"Block {n:X2}: no answer to the write ({frame.Length}-byte frame); the read-back shows " +
                          $"it was not stored.\n  expected: {Hex.Of(data)}\n  read    : {Hex.Of(got)}");
                if (!answered) log?.Invoke($"Block {n:X2}: read-back matches; stored without an answer");
            }
            log?.Invoke($"Block {n:X2}: {data.Length,2} bytes written" + (verify ? " and verified" : ""));
            progress?.Invoke(i + 1, order.Count);
        }
        return order;
    }

    /// <summary>Coding marker hand-shake (0E, 0F, 0E) and reset (1C 00), as the BMW software does.
    /// reset = false only if the state already runs live in the DSP.</summary>
    public static byte[] Finish(ILink link, Action<string>? log = null, bool reset = true)
    {
        var marker = Ds2.Payload(link.Transact(Ds2.Build(Ds2.CmdReadMarker)));
        if (marker.Length != 3) throw new InvalidOperationException("unexpected marker length: " + Hex.Of(marker));
        log?.Invoke($"Coding marker read    : {Hex.Of(marker)}");
        link.Transact(Ds2.Build(Ds2.CmdWriteMarker, marker));
        log?.Invoke($"Coding marker set     : {Hex.Of(marker)}");
        var back = Ds2.Payload(link.Transact(Ds2.Build(Ds2.CmdReadMarker)));
        log?.Invoke($"Coding marker checked : {Hex.Of(back)}");
        if (!back.AsSpan().SequenceEqual(marker))
            throw new InvalidOperationException($"Marker mismatch: {Hex.Of(marker)} written, {Hex.Of(back)} read");
        if (reset)
        {
            link.Transact(Ds2.Build(Ds2.CmdControl, 0x00));
            log?.Invoke("Reset sent (1C 00)");
        }
        return marker;
    }
}
