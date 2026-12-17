using System.Globalization;
using System.Text.Json.Nodes;

namespace Dsp2.Core;

public sealed record DelayState(bool Marked, bool Complete, List<int> Groups, List<int> Fine);

/// <summary>Two-stage delay of the delay mod firmware (docs/FIRMWARE.md).
/// Groups VL VR HL HR: block 12 bytes 0..11 (4 x 24-bit samples) → Y:$AC..$AF of target 1, marker
/// block 12 byte 30 + block 13 bytes 0..1. Fine 0..11: records 36..39 words 0..2, budget 500 samples,
/// marker record 39 word 4. Live: groups 1C 14 01 + host packet, fine 1C 22 i 3A + 15 bytes, muted.</summary>
public static class DelayMod
{
    public const int Fs = 44100, Magic = 0x444C59, GroupMax = 2729, FineBudget = 500, MuteMdb = 60000;
    public static readonly string[] Groups = ["VL", "VR", "HL", "HR"];
    public static readonly int[] ReservedRecords = [36, 37, 38, 39];
    public static readonly HashSet<int> ReservedPool = ReservedRecords.Select(r => 12 + r).ToHashSet();
    public static readonly int[] Internal = [0x12, 0x13];
    public static readonly int[] Required = [0x12, 0x13, 0x45, .. Enumerable.Range(0x47, 0x7E - 0x47)];
    static readonly byte[] MagicBytes = S24.UBytes(Magic);

    /// <summary>Milliseconds (',' accepted) → whole samples, half up.</summary>
    public static int Samples(string ms)
    {
        var t = ms.Trim().Replace(',', '.');
        if (t == "") t = "0";
        if (!decimal.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0)
            throw new ArgumentException("Delay must be a finite, non-negative number of ms.");
        return (int)Math.Round(v * Fs / 1000, MidpointRounding.AwayFromZero);
    }

    public static int Samples(double ms) => Samples(ms.ToString("R", CultureInfo.InvariantCulture));
    public static double Ms(int n) => n * 1000.0 / Fs;

    static byte[] BankOf(CodingData cd) => (byte[])(Bank.Stream(cd) ?? throw new ArgumentException("Filter bank incomplete (blocks 47..7D).")).Clone();

    static IEnumerable<int> FineOffsets()
        => ReservedRecords.SelectMany(r => Enumerable.Range(0, 3).Select(k => Bank.HeaderLen + Bank.RecLen * r + 2 + 3 * k));

    /// <summary>Markers and values; tolerant of partial backups.</summary>
    public static DelayState State(CodingData cd)
    {
        var internalBytes = (cd.Get(0x12) ?? []).Concat(cd.Get(0x13) ?? []).ToArray();
        bool groupMark = internalBytes.Length >= 33 && internalBytes.AsSpan(30, 3).SequenceEqual(MagicBytes);
        var s = Bank.Stream(cd);
        if (s == null)
        {
            var b72 = cd.Get(0x72) ?? [];
            bool fm = b72.Length >= 16 && b72.AsSpan(13, 3).SequenceEqual(MagicBytes);   // X:$1FF = block 72 13..15
            return new DelayState(groupMark || fm, false, [], []);
        }
        int rec39 = Bank.HeaderLen + Bank.RecLen * 39 + 2;
        bool fineMark = s.AsSpan(rec39 + 12, 3).SequenceEqual(MagicBytes);
        var groups = internalBytes.Length >= 33 ? Enumerable.Range(0, 4).Select(i => S24.ReadU(internalBytes, 3 * i)).ToList() : [];
        return new DelayState(groupMark || fineMark, groupMark && fineMark && groups.Count > 0, groups,
                              FineOffsets().Select(p => S24.ReadU(s, p)).ToList());
    }

    /// <summary>Routing or records that touch the reserved records 36..39.</summary>
    public static List<string> ReservedConflicts(CodingData cd)
    {
        var s = BankOf(cd);
        var issues = new List<string>();
        for (int i = 0; i < 24; i++)
            if (ReservedPool.Contains(s[i])) issues.Add($"routing byte {i} reads bq{s[i] - 12}");
        for (int r = 0; r < Bank.NRec; r++)
        {
            int src = s[Bank.HeaderLen + Bank.RecLen * r + 1];
            if (ReservedPool.Contains(src)) issues.Add($"bq{r} reads bq{src - 12}");
            else if (ReservedRecords.Contains(r) && src != Bank.PoolZero) issues.Add($"bq{r} is reserved (source must be 3A)");
        }
        return issues;
    }

    public static void CheckValues(IReadOnlyList<int> groups, IReadOnlyList<int> fine)
    {
        if (groups.Count != 4 || fine.Count != 12) throw new ArgumentException("Four group values and twelve fine values required.");
        if (groups.Any(g => g < 0 || g > GroupMax))
            throw new ArgumentException($"Group delay range 0..{GroupMax} samples ({Ms(GroupMax):F3} ms).");
        if (fine.Any(f => f < 0) || fine.Sum() > FineBudget)
            throw new ArgumentException($"Fine delays exceed the shared budget of {FineBudget} samples ({Ms(FineBudget):F3} ms): {fine.Sum()}.");
    }

    /// <summary>New block set with the given sample values; CRC updated, 45:05 cleared.</summary>
    public static CodingData Configure(CodingData cd, IReadOnlyList<int> groups, IReadOnlyList<int> fine)
    {
        CheckValues(groups, fine);
        foreach (int b in Internal)
            if ((cd.Get(b)?.Length ?? 0) != 31) throw new ArgumentException($"Internal block {b:X2} missing or not 31 bytes.");
        if ((cd.Get(0x45)?.Length ?? 0) != 16) throw new ArgumentException("Coding block 45 missing.");
        var bank = BankOf(cd);
        if (Crc16Arc.Compute(bank.AsSpan(0, 878)) != ((bank[878] << 8) | bank[879]))
            throw new ArgumentException("Filter bank CRC of the input does not match.");
        var issues = ReservedConflicts(cd);
        if (issues.Count > 0) throw new ArgumentException("Reserved records 36..39 in use: " + string.Join("; ", issues.Take(4)));
        var o = cd.Clone();
        var b12 = (byte[])o[0x12].Clone();
        var b13 = (byte[])o[0x13].Clone();
        for (int i = 0; i < 4; i++) S24.UBytes(groups[i]).CopyTo(b12, 3 * i);
        b12[30] = MagicBytes[0];
        b13[0] = MagicBytes[1];
        b13[1] = MagicBytes[2];
        o.Set(0x12, b12);
        o.Set(0x13, b13);
        for (int i = 0; i < ReservedRecords.Length; i++)
        {
            int r = ReservedRecords[i];
            var words = fine.Skip(3 * i).Take(3).Concat([0, r == 39 ? Magic : 0]);
            int pos = Bank.HeaderLen + Bank.RecLen * r + 2;
            words.SelectMany(S24.UBytes).ToArray().CopyTo(bank, pos);
        }
        ushort crc = Crc16Arc.Compute(bank.AsSpan(0, 878));
        bank[878] = (byte)(crc >> 8);
        bank[879] = (byte)crc;
        for (int i = 0; i <= Bank.LastBlock - Bank.FirstBlock; i++) o.Set(Bank.FirstBlock + i, bank.AsSpan(16 * i, 16));
        var b45 = (byte[])o[0x45].Clone();
        b45[5] = 0;     // legacy rear delay is bypassed by the mod
        o.Set(0x45, b45);
        return o;
    }

    /// <summary>State of a complete, canonical delay configuration, else ArgumentException.</summary>
    public static DelayState Validate(CodingData cd)
    {
        var s = State(cd);
        if (!s.Complete) throw new ArgumentException("No complete delay configuration (both markers required).");
        CheckValues(s.Groups, s.Fine);
        var rebuilt = Configure(cd, s.Groups, s.Fine);
        if (Required.Where(b => b != 0x45).Any(b => !rebuilt.SameBlock(cd, b)))
            throw new ArgumentException("Delay parameters or reserved record words are not canonical.");
        return s;
    }

    /// <summary>Host protocol: word 0 = cmd&lt;&lt;12 | length, word 1 = offset&lt;&lt;12 | index.</summary>
    public static byte[] HostPacket(char space, int index, int offset, IReadOnlyList<int> words)
    {
        int cmd = space switch { 'X' => 1, 'Y' => 2, _ => throw new ArgumentException("Space X or Y.") };
        return new[] { (cmd << 12) | (words.Count + 2), (offset << 12) | index }.Concat(words).SelectMany(S24.UBytes).ToArray();
    }

    /// <summary>1C 14 &lt;target&gt; &lt;packet&gt;: 3E:50BC → 39:A17A → sender 3D:8000.</summary>
    public static byte[] RawHostFrame(int target, byte[] packet)
    {
        if (target is not (1 or 2)) throw new ArgumentException("Target 1 or 2.");
        return Ds2.CheckFrameLength(Ds2.Build(Ds2.CmdControl, new byte[] { 0x14, (byte)target }.Concat(packet).ToArray()), "1C 14");
    }

    public static byte[] GroupFrame(IReadOnlyList<int> groups) => RawHostFrame(1, HostPacket('Y', 4, 1, groups));

    public static List<byte[]> FineFrames(IReadOnlyList<int> fine)
        => ReservedRecords.Select((r, i) => Live.RecordFrame(r, Bank.PoolZero,
               fine.Skip(3 * i).Take(3).Concat([0, r == 39 ? Magic : 0]).SelectMany(S24.UBytes).ToArray())).ToList();

    public static byte[] DacFrame(IEnumerable<int> mdb)
        => Ds2.Build(Ds2.CmdControl, new[] { Live.Dac }.Concat(mdb.SelectMany(v => new[] { (byte)(v >> 8), (byte)v })).ToArray());

    /// <summary>Steps that move the DSP from cur to target delay values, muted.</summary>
    public static List<LiveStep> Frames(DelayState? cur, DelayState target, IEnumerable<int> levelsMdb)
    {
        var steps = new List<LiveStep>();
        if (cur == null || !target.Groups.SequenceEqual(cur.Groups))
            steps.Add(new("Delay groups " + string.Join(' ', target.Groups), GroupFrame(target.Groups)));
        if (cur == null || !target.Fine.SequenceEqual(cur.Fine))
            steps.AddRange(ReservedRecords.Zip(FineFrames(target.Fine), (r, f) => new LiveStep($"Delay fine bq{r}", f)));
        if (steps.Count == 0) return [];
        return [new("DAC mute (delay change)", DacFrame(Enumerable.Repeat(MuteMdb, 12))), .. steps,
                new("DAC levels restored", DacFrame(levelsMdb))];
    }
}

public sealed record ModInfo(int Family, string FamilyName, string Version, byte[] BaseIdent, int Schema,
                             IReadOnlySet<string> Features, string Part, string Date);

public sealed record FirmwareProfile(string Id, string Kind, string Source, string Name, int? Crc,
                                     IReadOnlySet<string> Features, ModInfo? Mod, string Ident)
{
    public bool Has(string feature) => Features.Contains(feature);

    public string Summary()
    {
        var feats = Features.Count > 0 ? string.Join(", ", Features.Order(StringComparer.Ordinal)) : "none";
        var crc = Crc is int c ? $", CRC {c:X4}" : "";
        return $"{Name}  [{Source}{crc}; features: {feats}]";
    }
}

/// <summary>Firmware identification: ident (SW/DI/CI from 3E:4005), stored flash CRC 3F:DFFC and the
/// mod info block 3A:8000 (layout 1: 'T2MD', layout, family, version, base SW/DI/CI, schema, feature
/// bits, base part BCD, build date BCD, reserved, CRC-16/ARC over bytes 0..29).</summary>
public static class Firmware
{
    public const int ModInfoPage = 0x3A, ModInfoAddr = 0x8000, ModInfoLen = 32, ModInfoOffset = 0xA8000, CrcAddr = 0xDFFC;
    public const int Layout = 1, FamilyDelay = 1;
    static readonly byte[] Magic = "T2MD"u8.ToArray();
    public static readonly Dictionary<int, string> FeatureBits = new()
        { [0] = "delay2", [1] = "raw_host", [2] = "live_bank", [3] = "surround", [4] = "rear_delay", [5] = "rx_guard", [6] = "write37" };
    public static readonly IReadOnlySet<string> BmwFeatures = new HashSet<string> { "surround", "rear_delay", "live_bank", "raw_host" };
    public static readonly IReadOnlySet<string> DelayFeatures = new HashSet<string> { "delay2", "live_bank", "raw_host" };

    public sealed record Known(string Id, string Kind, int Crc, string Sha256, string Name, IReadOnlySet<string> Features);

    public static readonly Known[] KnownImages =
    [
        new("bmw-9138102-ci03", "bmw", 0x3DC3, "44ae09c54a0a956944613e4e28acd4aafebb85340b25bac6155e5ab3837d64c7",
            "BMW 9.138.102 SW02 DI06 CI03", BmwFeatures),
        new("bmw-9125751-ci02", "bmw", 0xC02D, "9d0204188c3cbe43", "BMW 9.125.751 SW02 DI06 CI02", BmwFeatures),
        new("mod-delay-0.1", "mod", 0x262A, "38ba906fda073440232c8670b90e74297b5f627a99545af5bcec640fe5f6ac5d",
            "Mod: two-stage delay 0.1 (base 9.138.102 CI03)", DelayFeatures),
    ];

    static byte[] Bcd(long value, int digits)
    {
        var t = value.ToString(new string('0', digits));
        return Enumerable.Range(0, digits / 2).Select(i => Convert.ToByte(t.Substring(2 * i, 2), 16)).ToArray();
    }

    public static byte[] BuildModInfo(int family, int major, int minor, byte[] baseIdent, IEnumerable<string> features, long part, long date)
    {
        var f = features.ToHashSet();
        var unknown = f.Except(FeatureBits.Values).Order(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0) throw new ArgumentException($"Unknown feature(s): {string.Join(", ", unknown)}");
        uint bits = 0;
        foreach (var (bit, name) in FeatureBits) if (f.Contains(name)) bits |= 1u << bit;
        var body = Magic.Concat(new byte[] { Layout, (byte)family, (byte)major, (byte)minor }).Concat(baseIdent).Append((byte)1)
            .Concat(new[] { (byte)(bits >> 24), (byte)(bits >> 16), (byte)(bits >> 8), (byte)bits })
            .Concat(Bcd(part, 8)).Concat(Bcd(date, 8)).Concat(Enumerable.Repeat((byte)0xFF, 6)).ToArray();
        ushort crc = Crc16Arc.Compute(body);
        return [.. body, (byte)(crc >> 8), (byte)crc];
    }

    public static ModInfo? ParseModInfo(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < ModInfoLen || !raw[..4].SequenceEqual(Magic)) return null;
        if (Crc16Arc.Compute(raw[..30]) != ((raw[30] << 8) | raw[31]) || raw[4] != Layout) return null;
        uint bits = (uint)((raw[12] << 24) | (raw[13] << 16) | (raw[14] << 8) | raw[15]);
        string family = raw[5] == FamilyDelay ? "two-stage delay" : $"family {raw[5]}";
        return new ModInfo(raw[5], family, $"{raw[6]}.{raw[7]}", raw[8..11].ToArray(), raw[11],
                           FeatureBits.Where(kv => ((bits >> kv.Key) & 1) != 0).Select(kv => kv.Value).ToHashSet(),
                           Hex.Of(raw[16..20], "")[1..], Hex.Of(raw[20..24], ""));
    }

    public static FirmwareProfile ProfileFrom(JsonObject? info, int? storedCrc, byte[]? modRaw)
    {
        string ident = info == null ? "" : $"SW{info.Str("sw") ?? "?"} DI{info.Str("di") ?? "?"} CI{info.Str("ci") ?? "?"}";
        var mod = modRaw != null ? ParseModInfo(modRaw) : null;
        if (mod != null)
        {
            var p = mod.Part;
            return new FirmwareProfile($"mod-{mod.Family}-{mod.Version}", "mod", "mod info block",
                $"Mod: {mod.FamilyName} {mod.Version} (base {p[0]}.{p[1..4]}.{p[4..]})", storedCrc, mod.Features, mod, ident);
        }
        foreach (var k in KnownImages)
            if (storedCrc == k.Crc)
                return new FirmwareProfile(k.Id, k.Kind, "stored flash CRC", k.Name, storedCrc, k.Features, null, ident);
        string crc = storedCrc is int c ? c.ToString("X4") : "----";
        return new FirmwareProfile("unknown", "unknown", "stored flash CRC",
            $"Unknown firmware (CRC {crc}, {(ident == "" ? "no ident" : ident)})", storedCrc,
            new HashSet<string> { "surround", "rear_delay" }, null, ident);
    }

    /// <summary>Ident (if not given) plus two 06 reads. Read-only.</summary>
    public static FirmwareProfile Detect(ILink link, JsonObject? info = null)
    {
        info ??= Device.Identify(link);
        var c = Device.ReadMem(link, CrcAddr, 2);
        var modRaw = Device.ReadMem(link, ModInfoAddr, ModInfoLen, ModInfoPage);
        return ProfileFrom(info, (c[0] << 8) | c[1], modRaw);
    }

    public static FirmwareProfile ImageProfile(byte[] img, JsonObject? info = null)
        => ProfileFrom(info, FlashImage.StoredCrc(img), img[ModInfoOffset..(ModInfoOffset + ModInfoLen)]);

    /// <summary>Profile from a coding backup: delay markers present → delay mod parameters.</summary>
    public static FirmwareProfile OfflineProfile(CodingData cd)
        => DelayMod.State(cd).Marked
            ? new("eeprom-delay", "mod", "EEPROM delay markers", "Delay parameters in EEPROM (no device ident)", null, DelayFeatures, null, "")
            : new("eeprom-bmw", "bmw", "EEPROM", "BMW coding (no device ident)", null, BmwFeatures, null, "");
}
