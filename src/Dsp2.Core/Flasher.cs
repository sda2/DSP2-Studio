using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;

namespace Dsp2.Core;

/// <summary>Abort. State says in which state the device probably is.</summary>
public class FlashException(string message, string state, Exception? inner = null) : Exception(message, inner)
{
    public string State { get; } = state;
}

public sealed record FlashTarget(byte[] Image, string Sha256, ushort Crc);
public sealed record KernelSet(List<(int Address, byte[] Data)> Regions, JsonObject Manifest);

/// <summary>DS2/K-Bus flasher for the MCU flash (EXPERIMENTAL), via the resident boot loader.
/// research report KLINE_FLASH_ANALYSE_2026-10-23 (not published), research report KLINE_RAM_KERNELS_2026-10-28 (not published), docs/FLASHER.md.
/// Sequence (every step aborts on deviation): check target and kernels; ident, back up flash and coding;
/// outside the application device = target (or keep a known loader); 1C 30, kernels via 07 F0, read back
/// via 06; 1C 31 erase; 07 FF packets of 26 bytes; 1C 32 CRC; restart, full read-back, compare.
/// --recovery: device in the loader; no ident, no backup, no read-back (loader CRC 8389 checks).
/// Both EEPROMs stay untouched (kernels erase only 38-3E:8000-BFFF and 3F:8000-9FFF).</summary>
public sealed class Flasher
{
    public const string OriginalSha = "44ae09c54a0a956944613e4e28acd4aafebb85340b25bac6155e5ab3837d64c7";
    public static readonly Dictionary<string, string> KnownLoaders = new()
    {
        ["dd6b4fde00060844da36ae85c8b97bfcddfad6a4253c22518bf16d14828a1f10"] = "9.138.102 CI03 (bench)",
        ["643c1b095fc2d71978447e8c9b843d4d470e4d454f6b885497e3c7ccbcf233de"] = "9.125.751 CI02 (car)",
    };
    public const ushort LoaderCrc = 0x8389;
    static readonly (int Address, int Size, string Name)[] KernelRegions =
        [(0x1800, 310, "erase_EXPERIMENTAL.bin"), (0x1A00, 212, "program_EXPERIMENTAL.bin")];
    public const int Chunk = 26;
    public static readonly TimeSpan TimeoutDefault = TimeSpan.FromSeconds(2), TimeoutErase = TimeSpan.FromSeconds(90),
                                    TimeoutFinish = TimeSpan.FromSeconds(20);
    public const int PacketRetries = 3;

    public static readonly Dictionary<int, string> NegativeText = new()
    {
        [0xAF] = "erase on loader entry failed (kernel CRC or kernel error)",
        [0xF5] = "erase failed (kernel CRC or kernel error)",
        [0xEA] = "program failed (kernel error)",
        [0xD4] = "final CRC does not match the written flash",
        [0xC9] = "not enabled (1C 30 missing) or invalid length",
        [0xDF] = "invalid mode or RAM address",
        [0x9D] = "unknown sub-command",
        [0xB0] = "refused by the application",
    };

    // ------------------------------------------------------------- helpers --

    public static int Offset(int page, int address) => ((page - 0x30) << 16) + address;

    static readonly Lazy<bool[]> Mask = new(() =>
    {
        var m = new bool[FlashImage.FileSize];
        for (int page = 0x38; page < 0x40; page++)
        {
            int start = Offset(page, 0x8000), size = page == 0x3F ? 0x2000 : 0x4000;
            Array.Fill(m, true, start, size);
        }
        return m;
    });

    /// <summary>True for every file offset that erase/program may change.</summary>
    public static bool[] AppMask() => Mask.Value;

    public static string LoaderSha(byte[] image)
    {
        var m = AppMask();
        var outside = new byte[image.Length - m.Count(x => x)];
        int j = 0;
        for (int i = 0; i < image.Length; i++) if (!m[i]) outside[j++] = image[i];
        return FlashImage.Sha256(outside);
    }

    /// <summary>Application of target, everything else (boot loader, vectors) from device.</summary>
    public static byte[] WithLoader(byte[] target, byte[] device)
    {
        var m = AppMask();
        var o = new byte[target.Length];
        for (int i = 0; i < o.Length; i++) o[i] = m[i] ? target[i] : device[i];
        return o;
    }

    /// <summary>Write packets (page, address, data) without CRC/mark 3F:9FFC-9FFF.</summary>
    public static List<(int Page, int Address, byte[] Data)> Packets(byte[] image, bool skipFF = true)
    {
        var o = new List<(int, int, byte[])>();
        for (int page = 0x38; page < 0x40; page++)
        {
            int end = page == 0x3F ? 0x9FFC : 0xC000;
            for (int address = 0x8000; address < end; address += Chunk)
            {
                int start = Offset(page, address);
                var data = image[start..(start + Math.Min(Chunk, end - address))];
                if (skipFF && data.All(b => b == 0xFF)) continue;
                o.Add((page, address, data));
            }
        }
        return o;
    }

    public static FlashTarget LoadTarget(string path, bool allowOther = false)
    {
        var image = File.ReadAllBytes(path);
        if (image.Length != FlashImage.FileSize)
            throw new FlashException($"{path}: {image.Length} bytes, expected 2 MiB in BDM layout", "unchanged");
        var sha = FlashImage.Sha256(image);
        if (!ModPatch.KnownSha256.Contains(sha) && !allowOther)
            throw new FlashException($"{path}: SHA-256 {sha[..16]}... is not a known image (supported BMW original or built-in mod; " +
                                     "other images need --other-image)", "unchanged");
        var crc = FlashImage.Crc(image);
        if (crc != FlashImage.StoredCrc(image))
            throw new FlashException($"Target image: CRC calculated {crc:X4}, stored {FlashImage.StoredCrc(image):X4}", "unchanged");
        if (image[FlashImage.CrcOffset + 2] != 0 || image[FlashImage.CrcOffset + 3] != 0)
            throw new FlashException("Target image: valid mark 3F:9FFE is not 0000", "unchanged");
        return new FlashTarget(image, sha, crc);
    }

    /// <summary>Kernel pair from a folder (manifest.json + two .bin), or the embedded FPROT pair
    /// (folder = null; preflight accepts block-0 protection D7 or C7).</summary>
    public static KernelSet LoadKernels(string? folder = null)
    {
        Func<string, byte[]> read = folder != null
            ? name => File.ReadAllBytes(Path.Combine(folder, name))
            : name =>
            {
                using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Dsp2.Core.Kernels." + name)
                              ?? throw new FlashException($"Embedded kernel file {name} missing", "unchanged");
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                return ms.ToArray();
            };
        var manifest = JsonNode.Parse(Encoding.UTF8.GetString(read("manifest.json")))!.AsObject();
        var regions = new List<(int, byte[])>();
        foreach (var (address, size, name) in KernelRegions)
        {
            var data = read(name);
            if (data.Length != size) throw new FlashException($"{name}: {data.Length} instead of {size} bytes", "unchanged");
            var want = manifest["files"]?[name]?["sha256"]?.ToString();
            if (FlashImage.Sha256(data) != want) throw new FlashException($"{name}: SHA-256 does not match the manifest", "unchanged");
            regions.Add((address, data));
        }
        if (Crc16Arc.Compute(regions[0].Item2.Concat(regions[1].Item2).ToArray()) != LoaderCrc)
            throw new FlashException("Kernel pair fails the loader CRC 8389", "unchanged");
        return new KernelSet(regions, manifest);
    }

    public static string NegativeDescription(int code) => NegativeText.GetValueOrDefault(code, "unknown");

    /// <summary>Sends DS2 payload to 6A; returns the data after A0. Negative answers keep their code.</summary>
    public static byte[] Send(ILink link, byte[] payload, TimeSpan? timeout = null)
        => Ds2.Payload(link.Transact(Ds2.Build(payload[0], payload.AsSpan(1)), timeout ?? TimeoutDefault));

    static string Neg(NegativeResponseException e) => $"negative answer {e.Code:X2} ({NegativeDescription(e.Code)}): {e.Message}";

    // ------------------------------------------------------------- instance --

    readonly ILink _link;
    byte[] _target;
    string _targetSha;
    readonly ushort _targetCrc;
    readonly KernelSet _kernels;
    readonly Action<string> _print;
    readonly Action<int, int> _progress;
    readonly Func<string, bool> _confirm;
    readonly Func<byte[]?, byte[]> _readFlash;
    readonly Action<TimeSpan> _sleep;
    byte[]? _before;
    JsonObject? _beforeInfo;

    public bool Recovery { get; }
    /// <summary>Expected part number; null = the device must keep the part number it had before.</summary>
    public string? ExpectIdent { get; private set; }
    public bool KeepLoader { get; }
    public bool SkipFF { get; init; } = true;
    public bool Force { get; init; }
    public TimeSpan ResetWait { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan IdentTimeout { get; init; } = TimeSpan.FromSeconds(40);
    public string? LoaderNote { get; private set; }
    public int? Differ { get; private set; }
    public string State { get; private set; } = "unchanged";
    public JsonObject Protocol { get; }
    public string LogDir { get; }
    public string Stamp { get; }
    public string LogFile { get; }
    public byte[] Target => _target;

    public Flasher(ILink link, FlashTarget target, KernelSet kernels, string logDir, bool recovery = false,
                   string? expectIdent = null, bool keepLoader = false, Func<string, bool>? confirm = null,
                   Action<string>? log = null, Action<int, int>? progress = null, Func<byte[]?, byte[]>? readFlash = null,
                   Action<TimeSpan>? sleep = null)
    {
        _link = link;
        (_target, _targetSha, _targetCrc) = (target.Image, target.Sha256, target.Crc);
        _kernels = kernels;
        Recovery = recovery;
        if (recovery && expectIdent == null)
            throw new ArgumentException("Recovery needs the expected part number (no ident before).");
        ExpectIdent = expectIdent;
        KeepLoader = keepLoader;
        _confirm = confirm ?? (_ => false);
        _print = log ?? Console.WriteLine;
        _progress = progress ?? ((_, _) => { });
        _sleep = sleep ?? Thread.Sleep;
        // single read; CRC (before) or the known target (after) decides what is read again
        _readFlash = readFlash ?? (expect => FlashImage.Read(_link, log: Log, progress: _progress, expect: expect,
                                                             verify: expect == null ? FlashVerify.Crc : FlashVerify.None));
        LogDir = logDir;
        Stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        Directory.CreateDirectory(LogDir);
        LogFile = Path.Combine(LogDir, $"flash_{Stamp}.log");
        var kfiles = new JsonObject();
        foreach (var (name, info) in kernels.Manifest["files"]!.AsObject()) kfiles[name] = info?["sha256"]?.ToString();
        Protocol = new JsonObject
        {
            ["zeit_start"] = Now(),
            ["modus"] = recovery ? "recovery" : "anwendung",
            ["ziel_sha256"] = _targetSha,
            ["ziel_crc"] = _targetCrc.ToString("X4"),
            ["kernels"] = kfiles,
            ["kernel_quelle"] = kernels.Manifest["source"]?.ToString() ?? "kline_ram_kernels.asm",
            ["schritte"] = new JsonArray(),
        };
    }

    static string Now() => DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");

    public void Log(string text)
    {
        var line = $"{DateTime.Now:HH:mm:ss} {text}";
        _print(line);
        TextFile.Append(LogFile, line + "\n");
    }

    void Step(string name, params (string Key, object? Value)[] info)
    {
        var o = new JsonObject { ["schritt"] = name, ["zeit"] = Now() };
        foreach (var (k, v) in info) o[k] = v switch { null => null, JsonNode n => n, bool b => b, int i => i, long l => l, double d => d, _ => v.ToString() };
        Protocol["schritte"]!.AsArray().Add((JsonNode)o);
        Log($"[{name}] " + string.Join(", ", info.Select(x => $"{x.Key}={x.Value}")));
    }

    string SaveProtocol(string result, params (string Key, object? Value)[] extra)
    {
        Protocol["ergebnis"] = result;
        Protocol["endzustand"] = State;
        Protocol["zeit_ende"] = Now();
        foreach (var (k, v) in extra) Protocol[k] = v switch { null => null, int i => i, _ => v.ToString() };
        var path = Path.Combine(LogDir, $"flash_{Stamp}.json");
        TextFile.Write(path, PyJson.Dumps(Protocol, 1, false) + "\n");
        Log($"Log: {path}");
        return path;
    }

    // -------------------------------------------------------------- steps --

    int CheckDevice()
    {
        var info = Device.Identify(_link);
        Protocol["ident_vorher"] = info.DeepClone();
        Step("ident", ("sachnummer", info.Str("sachnummer")), ("hw", info.Str("hw")), ("ci", info.Str("ci")));
        ExpectIdent ??= info.Str("sachnummer");
        if (info.Str("sachnummer") != ExpectIdent)
            throw new FlashException($"Device reports {info.Str("sachnummer")}, expected {ExpectIdent}", "unchanged");
        Log("Reading the complete flash (backup) ...");
        var before = _readFlash(null);
        var path = Path.Combine(LogDir, $"flash_vorher_{Stamp}.bin");
        FlashImage.Save(path, before, info: info, source: "command 06, before flashing");
        var crc = FlashImage.Crc(before);
        Step("flash_vorher", ("datei", Path.GetFileName(path)), ("sha256", FlashImage.Sha256(before)),
             ("crc_berechnet", crc.ToString("X4")), ("crc_gespeichert", FlashImage.StoredCrc(before).ToString("X4")));
        if (crc != FlashImage.StoredCrc(before))
            throw new FlashException("Read flash has a wrong CRC; read uncertain, nothing written", "unchanged");
        var mask = AppMask();
        var outside = Enumerable.Range(0, FlashImage.FileSize).Where(i => !mask[i] && before[i] != _target[i]).ToList();
        if (outside.Count > 0 && KeepLoader)
        {
            var sha = LoaderSha(before);
            if (!KnownLoaders.TryGetValue(sha, out var name))
                throw new FlashException($"Boot loader of the device (SHA-256 {sha[..16]}...) is not one of the analysed loaders; --keep-loader refused", "unchanged");
            _target = WithLoader(_target, before);
            _targetSha = FlashImage.Sha256(_target);
            LoaderNote = $"{outside.Count} bytes outside the application differ: the device keeps its own boot loader ({name}).";
            Step("loader_behalten", ("lader", name), ("abweichend", outside.Count), ("ziel_sha256", _targetSha));
        }
        else if (outside.Count > 0)
            throw new FlashException($"{outside.Count} bytes outside the application (boot loader/vectors) differ from the target, " +
                                     $"first at file {outside[0]:X6} (device with another boot loader: --keep-loader)", "unchanged");
        _before = before;
        _beforeInfo = info;
        int differ = Enumerable.Range(0, before.Length).Count(i => before[i] != _target[i]);
        Step("vergleich_vorher", ("abweichende_bytes", differ));
        Log("Backing up the coding blocks ...");
        var (blocks, failed) = Device.ReadAll(_link, Ds2.ParseRanges(CodingFiles.DefaultBlocks));
        if (failed.Count > 0 || blocks.Count == 0)
            throw new FlashException($"Coding backup incomplete ({failed.Count} blocks missing)", "unchanged");
        blocks.Info = info;
        var files = CodingFiles.Save(Path.Combine(LogDir, $"codierung_vorher_{Stamp}"), blocks);
        Step("codierung_gesichert", ("bloecke", blocks.Count), ("dateien", new JsonArray(files.Select(f => (JsonNode)Path.GetFileName(f)).ToArray())));
        return differ;
    }

    void UploadKernels()
    {
        Send(_link, [0x1C, 0x30]);
        Step("freigabe_1C30");
        foreach (var (address, data) in _kernels.Regions)
            for (int i = 0; i < data.Length; i += Chunk)
            {
                var part = data[i..Math.Min(data.Length, i + Chunk)];
                int a = address + i;
                Send(_link, new byte[] { 0x07, 0xF0, 0, (byte)(a >> 8), (byte)a, (byte)part.Length }.Concat(part).ToArray());
            }
        Step("kernels_geladen", ("bytes", _kernels.Regions.Sum(r => r.Data.Length)));
        if (Recovery) return;
        foreach (var (address, data) in _kernels.Regions)
        {
            var got = new List<byte>();
            for (int a = address; a < address + data.Length; a += 32)
                got.AddRange(Device.ReadMem(_link, a, Math.Min(32, address + data.Length - a)));
            if (!got.SequenceEqual(data))
            {
                int bad = Enumerable.Range(0, data.Length).First(i => got[i] != data[i]);
                throw new FlashException($"Kernel in RAM differs at {address + bad:X4}; nothing erased", "unchanged");
            }
        }
        Step("kernels_zurueckgelesen", ("ergebnis", "identical"));
    }

    void Erase()
    {
        Log("1C 31: entering the loader and erasing the application (up to 90 s) ...");
        State = "unknown: 1C 31 sent, erase possibly started";
        var t0 = Stopwatch.StartNew();
        try { Send(_link, [0x1C, 0x31], TimeoutErase); }
        catch (NegativeResponseException e)
        {
            State = "loader active; application probably unchanged if the kernel stopped before the first flash command (otherwise partly erased)";
            throw new FlashException($"1C 31: {Neg(e)}", State);
        }
        catch (TimeoutException)
        {
            throw new FlashException("1C 31: no answer. Do not repeat automatically; continue with --recovery (restart loader, load kernels, erase).", State);
        }
        State = "application erased, loader active";
        Step("geloescht_1C31", ("dauer_s", Math.Round(t0.Elapsed.TotalSeconds, 1)));
    }

    void Program()
    {
        var plan = Packets(_target, SkipFF);
        int total = plan.Count;
        Log($"Writing {total} packets ({plan.Sum(p => p.Data.Length)} bytes) ...");
        State = "application partly written, loader active (continue with --recovery)";
        var t0 = Stopwatch.StartNew();
        int retries = 0;
        for (int n = 1; n <= total; n++)
        {
            var (page, address, data) = plan[n - 1];
            var payload = new byte[] { 0x07, 0xFF, (byte)page, (byte)(address >> 8), (byte)address, (byte)data.Length }.Concat(data).ToArray();
            for (int attempt = 0; ; attempt++)
            {
                try { Send(_link, payload); break; }
                catch (NegativeResponseException e) { throw new FlashException($"Packet {page:X2}:{address:X4}: {Neg(e)}", State); }
                catch (Exception e) when (e is TimeoutException or Ds2ChecksumException or InvalidDataException)
                {
                    if (attempt == PacketRetries) throw new FlashException($"Packet {page:X2}:{address:X4}: {e.Message}", State);
                    retries++;
                    Log($"Packet {page:X2}:{address:X4}: {e.Message} - resending identical packet");
                }
            }
            if (n % 20 == 0 || n == total) _progress(n, total);
            if (n % 200 == 0 || n == total)
            {
                double rate = n / Math.Max(t0.Elapsed.TotalSeconds, 1e-6);
                Log($"  {n}/{total} packets, about {(int)((total - n) / rate)} s left");
            }
        }
        Step("geschrieben_07FF", ("pakete", total), ("wiederholungen", retries), ("dauer_s", Math.Round(t0.Elapsed.TotalSeconds, 1)));
    }

    void FinishFlash()
    {
        try { Send(_link, [0x1C, 0x32, (byte)(_targetCrc >> 8), (byte)_targetCrc], TimeoutFinish); }
        catch (NegativeResponseException e) { throw new FlashException($"1C 32: {Neg(e)}", State); }
        catch (TimeoutException) { Log("1C 32: no answer; checking after the restart"); }
        State = "final command sent, restart expected";
        Step("abschluss_1C32", ("crc", _targetCrc.ToString("X4")));
    }

    JsonObject WaitRestart()
    {
        _sleep(ResetWait);
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var info = Device.Identify(_link);
                Step("neustart", ("sachnummer", info.Str("sachnummer")));
                return info;
            }
            catch (Exception e) when (FlashImage.IsReadError(e))
            {
                if (deadline.Elapsed > IdentTimeout)
                    throw new FlashException($"No ident after the restart ({e.Message}). Ignition off/on if needed, then read again with --verify-only.", State);
                _sleep(TimeSpan.FromSeconds(1));
            }
        }
    }

    (bool Ok, int Diff, ushort CrcCalc, ushort CrcStored) Verify(JsonObject info, byte[]? image = null)
    {
        Protocol["ident_nachher"] = info.DeepClone();
        byte[] after;
        string path;
        if (image == null)
        {
            Log("Reading the complete flash for verification ...");
            after = _readFlash(_target);
            path = Path.Combine(LogDir, $"flash_nachher_{Stamp}.bin");
            FlashImage.Save(path, after, info: info, source: "command 06, after flashing");
        }
        else
        {
            after = image;
            path = Path.Combine(LogDir, $"flash_vorher_{Stamp}.bin");
        }
        if (KeepLoader && _before == null && KnownLoaders.ContainsKey(LoaderSha(after)))
            _target = WithLoader(_target, after);     // recovery / verify-only: loader from the read-back
        int diff = Enumerable.Range(0, FlashImage.FileSize).Count(i => after[i] != _target[i]);
        ushort crcCalc = FlashImage.Crc(after), crcStored = FlashImage.StoredCrc(after);
        ExpectIdent ??= info.Str("sachnummer");
        bool ok = info.Str("sachnummer") == ExpectIdent && diff == 0 && crcCalc == crcStored && crcStored == _targetCrc;
        State = ok ? "target firmware byte-identical" : "flash differs from the target";
        Step("pruefung", ("datei", Path.GetFileName(path)), ("sachnummer", info.Str("sachnummer")),
             ("crc_berechnet", crcCalc.ToString("X4")), ("crc_gespeichert", crcStored.ToString("X4")),
             ("abweichende_bytes", diff), ("sha256", FlashImage.Sha256(after)));
        return (ok, diff, crcCalc, crcStored);
    }

    public bool Run(bool verifyOnly = false)
    {
        try
        {
            if (verifyOnly) return Result(Verify(Device.Identify(_link)), false);
            if (!Recovery)
            {
                Differ = CheckDevice();
                if (Differ == 0 && !Force)
                {
                    Log("The flash already equals the target - nothing written.");
                    return Result(Verify(_beforeInfo!, _before), false);
                }
            }
            if (!_confirm(ConfirmText())) throw new FlashException("Not confirmed", State);
            UploadKernels();
            Erase();
            Program();
            FinishFlash();
            return Result(Verify(WaitRestart()), true);
        }
        catch (FlashException e)
        {
            Log($"ABORT: {e.Message}");
            Log($"State: {e.State}");
            SaveProtocol("aborted", ("fehler", e.Message));
            throw;
        }
        catch (OperationCanceledException)
        {
            Log($"ABORT by user. State: {State}");
            SaveProtocol("aborted", ("fehler", "user abort"));
            throw;
        }
        catch (Exception e)
        {
            var text = $"{e.GetType().Name}: {e.Message}";
            Log($"ABORT: {text}");
            Log($"State: {State}");
            SaveProtocol("aborted", ("fehler", text));
            throw new FlashException(text, State, e);
        }
    }

    public string ConfirmText()
    {
        string head;
        if (Recovery) head = "Recovery: device is in the loader (no ident, no backup possible).";
        else
        {
            var info = Protocol["ident_vorher"] as JsonObject;
            head = $"Device {info.Str("sachnummer")} (HW {info.Str("hw")}, CI {info.Str("ci")}); flash and coding backed up; " +
                   $"{Differ} bytes differ from the target." + (LoaderNote != null ? "\n" + LoaderNote : "");
        }
        return head + $"\nTarget: SHA-256 {_targetSha[..16]}..., CRC {_targetCrc:X4}.\n" +
               "The MCU flash will now be erased and rewritten (about 6 min). An abort from here on needs recovery or BDM.";
    }

    bool Result((bool Ok, int Diff, ushort CrcCalc, ushort CrcStored) r, bool written)
    {
        string via = _link is SerialLink and not KBusLink ? "In-Car (K-Line via cluster)" : "K-Bus";
        string label = written ? $"Written via DS2, verified via {via}" : $"Not written, verified via {via}";
        string result = r.Ok ? "passed" : "failed";
        Log($"{label}: {result} (CRC {r.CrcCalc:X4}/{r.CrcStored:X4}, {r.Diff} differing bytes)");
        SaveProtocol(result, ("bezeichnung", label), ("abweichende_bytes", r.Diff),
                     ("crc_berechnet", r.CrcCalc.ToString("X4")), ("crc_gespeichert", r.CrcStored.ToString("X4")));
        return r.Ok;
    }
}
