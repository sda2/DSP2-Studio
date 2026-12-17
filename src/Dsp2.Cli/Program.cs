using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Dsp2.Core;
using static Dsp2.Cli.Py;

namespace Dsp2.Cli;

/// <summary>dsp2: command line of DSP2-Studio (port of dsp_tool.py / dsp_flash.py).</summary>
public static class Program
{
    sealed class Fail(string message) : Exception(message);

    static AppSettings S = new();
    const string Exe = "dsp2";

    static readonly string[] Common = ["baud=v", "parity=v", "gap=v"];

    static readonly (string Name, string Help)[] Commands =
    [
        ("read", "Read the coding blocks (08)"),
        ("memread", "Read MCU memory via 06 (read-only)"),
        ("fwid", "Firmware detection: ident, stored flash CRC 3F:DFFC, mod info block 3A:8000 (read-only)"),
        ("info", "Software ident (1B 11), protection (1B 13), runtime values (1B 01), level (1B 14), read-only"),
        ("faults", "Read fault memory (04), read-only"),
        ("live-record", "1C 22: one filter record into DSP RAM (not stored)"),
        ("live-bank", "Whole bank into DSP RAM (1C 20/21/22/26/11/13), not stored"),
        ("write", "Write coding data (09, marker, reset 1C 00)"),
        ("patch", "Edit a file offline: attenuate, invert, DAC level, rear delay (CRC fixed)"),
        ("testset", "Create channel test files (solo/binaer/quelle)"),
        ("decode", "Decode the filters of a file"),
        ("mod-build", "Build the mod firmware from your own unmodified flash read (offline)"),
        ("flash", "Write the MCU flash, bench or --in-car (flash -h, docs/FLASHER.md)"),
        ("config", "Show the settings in use; --init writes a default appsettings.json"),
    ];

    public static int Main(string[] argv)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.CancelKeyPress += (_, e) => { Console.WriteLine("\nCancelled."); };
        try
        {
            S = AppSettings.Load();
            Live.LogPath = S.LiveLogPath;
            if (argv.Length == 0 || argv[0] is "-h" or "--help") return Help();
            var rest = argv.Skip(1).ToList();
            return argv[0] switch
            {
                "read" => Read(rest),
                "memread" => MemRead(rest),
                "fwid" => FwId(rest),
                "info" => Info(rest),
                "faults" or "fehler" => Faults(rest),
                "live-record" => LiveRecord(rest),
                "live-bank" => LiveBank(rest),
                "write" => Write(rest),
                "patch" => Patch(rest),
                "testset" => TestSet(rest),
                "decode" => Decode(rest),
                "flash" => Flash(rest),
                "mod-build" => ModBuild(rest),
                "config" => Config(rest),
                _ => throw new Args.UsageException($"invalid choice: '{argv[0]}'"),
            };
        }
        catch (Args.UsageException e)
        {
            if (e.Message.Length == 0) return Help(argv.Length > 0 ? argv[0] : null);
            Console.Error.WriteLine($"{Exe}: error: {e.Message}");
            return 2;
        }
        catch (Fail e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or InvalidDataException
                                       or NegativeResponseException or TimeoutException or Ds2ChecksumException
                                       or IOException or UnauthorizedAccessException or FormatException
                                       or KeyNotFoundException or ArithmeticException)
        {
            Console.Error.WriteLine($"ERROR: {e.Message}");
            return 1;
        }
    }

    static int Help(string? cmd = null)
    {
        if (cmd != null && Usage.TryGetValue(cmd, out var u))
        {
            Console.WriteLine($"usage: {Exe} {cmd} {u}");
            return 0;
        }
        Console.WriteLine($"usage: {Exe} <command> [options]   ({Exe} <command> -h for the options)\n");
        Console.WriteLine("DSP2-Studio CLI (BMW TOP-DSP2 amplifier): read, write, decode, live transfer, firmware.\n");
        foreach (var (n, h) in Commands) Console.WriteLine($"  {n,-12} {h}");
        Console.WriteLine($"\nSettings: {S.SourceFile ?? "defaults (no " + AppSettings.FileName + " next to the program)"}");
        Console.WriteLine("Common serial options: --port COMx --baud 9600 --parity E --gap 0.06 (defaults from the settings)");
        return 0;
    }

    static readonly Dictionary<string, string> Usage = new()
    {
        ["read"] = "[--port COMx | --replay TRACE] [--out BASE] [--blocks 0x00-0x1A,0x40-0xBE] [--all] [--retries 2] [--quiet]",
        ["memread"] = "[--port COMx] [--addr HEX --len 16 --page 0] [--flash [--pages 38,...,3F] [--out FILE.bin]]",
        ["fwid"] = "[--port COMx]",
        ["info"] = "[--port COMx | --dry-run] [--what all|sw|protection|values|level]",
        ["faults"] = "[--port COMx | --dry-run | --eeprom IMAGE | --in BACKUP]",
        ["live-record"] = "--in FILE --record N [--coeff b0,b1,b2,a1,a2 | --from FILE] [--max-gain-db 12] (--dry-run | --port COMx --yes) [--fs 44100]",
        ["live-bank"] = "--in FILE (--from FILE | --restore [--before FILE]) [--limiter] [--max-gain-db 12] (--dry-run | --port COMx --yes) [--fs 44100]",
        ["write"] = "--in FILE (--port COMx | --dry-run [--verify-against CAPTURE]) [--blocks SPEC] [--no-crc] [--no-readback] [--yes]",
        ["patch"] = "--in FILE --out BASE [--attenuate SRC]... [--attenuate-output K]... [--invert K]... [--dac-db K=DB]... [--rear-delay-ms MS] [--db -20] [--force] [--fs 44100]",
        ["testset"] = "--in FILE --out FOLDER [--mode solo|binaer|quelle] [--vehicle E85] [--fs 44100]",
        ["decode"] = "--in FILE [--fs 44100]",
        ["flash"] = "[--port COMx] [--in-car | --bench] [--image FILE] [--kernels FOLDER] [--other-image] [--keep-loader] [--recovery --expect PART] [--verify-only] [--force] [--all-packets] [--yes]",
        ["mod-build"] = "--base FLASH.bin [--out MOD.bin] | --list",
        ["config"] = "[--init]",
    };

    // ------------------------------------------------------------------ helpers --

    static void P(string s = "") => Console.WriteLine(s);

    static ILink OpenLink(Args a, string? port = null)
        => S.OpenLink(S.Line(port ?? a.Str("port"), a.Int("baud"), a.Str("parity"), a.Double("gap")));

    static double Fs(Args a) => a.Double("fs") ?? S.Fs;

    static string Desc(FilterType t, double? f0, double? q, double gain)
        => t.Display() + (f0 is { } f && f != 0 ? $", f0 {F(f, 1)} Hz" : "") + (q is { } x && x != 0 ? $", Q {F(x, 2)}" : "")
           + (t == FilterType.PeakEq ? $", {F(gain, 1, true)} dB" : "");

    static void Describe(string label, Coeffs c, double fs)
    {
        var r = Biquad.Analyse(c, fs);
        P($"  {label}: {Desc(r.Type, r.F0, r.Q, r.Gain)}");
        P("    b0 b1 b2 a1 a2 = " + string.Join(' ', c.ToArray().Select(v => F(v, 6, true))));
    }

    static string JoinX(IEnumerable<int> v) => string.Join(", ", v.Select(n => X(n)));

    // --------------------------------------------------------------- commands --

    static int Read(List<string> argv)
    {
        var a = Args.Parse("read", argv, [.. Common, "port=v", "replay=v", "out=v", "blocks=v", "all=f", "retries=v", "quiet=f"]);
        if (a.Has("port") && a.Has("replay")) throw new Args.UsageException("read: --port and --replay exclude each other");
        JsonObject? info = null;
        CodingData blocks;
        List<(int Block, string Error)> failed;
        using (var link = a.Has("replay") ? new ReplayLink(a.Str("replay")!) : OpenLink(a))
        {
            try
            {
                info = Device.Identify(link);
                P("Device: " + PyJson.Dumps(info, null, false));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Console.Error.WriteLine($"Ident failed ({e.Message}) - reading anyway.");
            }
            var wanted = a.Flag("all") ? Enumerable.Range(0, 0x100).ToList() : Ds2.ParseRanges(a.Str("blocks") ?? CodingFiles.DefaultBlocks);
            (blocks, failed) = Device.ReadAll(link, wanted, a.Int("retries") ?? 2, log: a.Flag("quiet") ? _ => { } : P);
        }
        if (blocks.Count == 0) throw new Fail("No block read.");
        blocks.Info = info;
        var outBase = a.Str("out") ?? Path.Combine(EnsureDir(S.BackupDir), CodingFiles.SuggestName(info, "Backup", S.BackupDir));
        foreach (var p in CodingFiles.Save(outBase, blocks, S.SaveFormats)) P("Written: " + p);
        if (Bank.CheckCrc(blocks) is { } r)
            P($"Filter bank CRC: calculated {Hx(r.Calc, 6)}, stored {Hx(r.Stored, 6)} -> {(r.Calc == r.Stored ? "OK" : "MISMATCH")}");
        if (failed.Count > 0)
            P($"Not read ({failed.Count}): " + JoinX(failed.Take(32).Select(f => f.Block)));
        return 0;
    }

    static string EnsureDir(string d)
    {
        Directory.CreateDirectory(d);
        return d;
    }

    static int MemRead(List<string> argv)
    {
        var a = Args.Parse("memread", argv, [.. Common, "port=v", "addr=v", "len=v", "page=v", "flash=f", "pages=v", "out=v"]);
        JsonObject info;
        byte[] img;
        List<int> pages;
        string port;
        using (var link = OpenLink(a))
        {
            port = link.Port;
            info = Device.Identify(link);
            P($"Ident: SW {info.Str("sw")}, DI {info.Str("di")}, CI {info.Str("ci")}");
            var m = Device.ReadMem(link, Device.IdentFlash, 3);
            bool same = $"{X(m[0])}{X(m[1])}{X(m[2])}" == $"{info.Str("sw")}{info.Str("di")}{info.Str("ci")}";
            P($"Flash 3E:4005-4007: SW {X(m[0])}, DI {X(m[1])}, CI {X(m[2])}"
              + (same ? "  (matches the ident)" : "  (differs from the ident: other version, check addresses)"));
            if (a.Str("addr") is { } addr)
            {
                int ad = Args.ParseHex("addr", addr), pg = Args.ParseHex("page", a.Str("page") ?? "0");
                var d = Device.ReadMem(link, ad, a.Int("len") ?? 16, pg);
                P($"{X(pg)}:{X(ad, 4)}: {Hex.Of(d)}");
            }
            if (!a.Flag("flash")) return 0;
            pages = (a.Str("pages") ?? string.Join(',', FlashImage.Pages.Select(p => X(p)))).Split(',')
                    .Select(p => Args.ParseHex("pages", p.Trim())).ToList();
            img = FlashImage.Read(link, pages, log: P);
        }
        var outPath = a.Str("out") ?? Path.Combine(EnsureDir(S.BackupDir),
                                                    CodingFiles.SuggestName(info, "Flash", S.BackupDir, [".bin", ".json"]) + ".bin");
        var side = FlashImage.Save(outPath, img, pages, info, $"diagnostic command 06 via {port}");
        P($"Written: {outPath} + {side}");
        int stored = FlashImage.StoredCrc(img);
        if (FlashImage.Pages.All(pages.Contains))
        {
            int calc = FlashImage.Crc(img);
            P($"Flash CRC: calculated {X(calc, 4)}, stored {X(stored, 4)} -> {(calc == stored ? "OK" : "MISMATCH")}");
        }
        P("Firmware: " + Firmware.ImageProfile(img, info).Summary());
        return 0;
    }

    static int FwId(List<string> argv)
    {
        var a = Args.Parse("fwid", argv, [.. Common, "port=v"]);
        FirmwareProfile p;
        using (var link = OpenLink(a)) p = Firmware.Detect(link);
        P($"Ident: {(string.IsNullOrEmpty(p.Ident) ? "-" : p.Ident)}");
        P("Firmware: " + p.Summary());
        if (p.Mod is { } m)
            P($"Mod info block 3A:8000: family {m.FamilyName}, version {m.Version}, " +
              $"base SW/DI/CI {string.Join(' ', m.BaseIdent.Select(x => X(x)))}, transfer schema {m.Schema}, build {m.Date}");
        return 0;
    }

    static int Info(List<string> argv)
    {
        var a = Args.Parse("info", argv, [.. Common, "port=v", "dry-run=f", "what=v"]);
        int[] all = [Device.InfoSw, Device.InfoProtect, Device.InfoValues, Device.InfoLevel];
        var subs = (a.Str("what") ?? "all") switch
        {
            "sw" => [Device.InfoSw],
            "protection" or "schutz" => [Device.InfoProtect],
            "values" or "werte" => [Device.InfoValues],
            "level" or "aussteuerung" => [Device.InfoLevel],
            "all" or "alle" => all,
            var w => throw new Args.UsageException($"info: --what: invalid choice: '{w}'"),
        };
        if (a.Flag("dry-run"))
        {
            P("Dry run, nothing sent. Telegrams (K-Line/DS2):");
            foreach (int s in subs)
            {
                if (s == Device.InfoValues)
                    P("  1B 01 <0..8>: " + string.Join(", ", Enumerable.Range(0, Device.ValueNames.Length)
                        .Select(k => Hex.Upper(Ds2.Build(Ds2.CmdInfo, 1, (byte)k)))));
                else if (s == Device.InfoLevel)
                    P("  1B 14 <0..2>: " + string.Join(", ", Enumerable.Range(0, 3).Select(k => Hex.Upper(Ds2.Build(Ds2.CmdInfo, 0x14, (byte)k)))));
                else
                    P($"  1B {X(s)}: {Hex.Upper(Device.InfoFrame(s))}");
            }
            P($"Expected: A0 + {Device.InfoLen} bytes (1B 11/13), + 4 bytes (1B 01), + 21 bytes (1B 14). " +
              "'negative answer 0xA2' = no diagnostic session (vehicle standing, channel 0 in window).");
            return 0;
        }
        using var link = OpenLink(a);
        foreach (int s in subs)
        {
            if (s == Device.InfoValues)
            {
                P("Runtime values (1B 01, low byte):");
                for (int k = 0; k < Device.ValueNames.Length; k++)
                {
                    int v = Device.ReadValue(link, k);
                    P($"  {k}: {v,3} ({Hx(v, 4)})  {Device.ValueNames[k]}");
                }
                continue;
            }
            if (s == Device.InfoLevel)
            {
                P(Device.LevelText(Device.DecodeLevel(Device.ReadLevel(link))));
                continue;
            }
            var d = Device.ReadInfo(link, s);
            if (s == Device.InfoSw)
            {
                var r = Device.DecodeSwIdent(d);
                P($"Software ident (1B 11): {r.Raw}");
                P($"  3E:4000 {X(r.B4000)}, 3E:4003 {X(r.B4003)}, 3E:4004 {X(r.B4004)}, DSP id {r.DspId}, 3E:4001-4002 {r.B4001_4002}");
            }
            else
            {
                var r = Device.DecodeProtection(d);
                P($"Protection values (1B 13): {r.Raw}");
                P($"  Channel 2: {Hx(r.Ch2, 4)}  (step 1 from {Hx(r.Step1, 4)}, step 2 from {Hx(r.Step2, 4)}, " +
                  $"cut-off from {Hx(r.Cutoff, 4)}, release below {Hx(r.End2, 4)})");
                P($"  Channel 3: {Hx(r.Ch3, 4)}  (threshold {Hx(r.Lim3, 4)}, release below {Hx(r.End3, 4)})");
                P($"  State: {r.State}  (raw values; temperature is an interpretation)");
            }
        }
        return 0;
    }

    static int Faults(List<string> argv)
    {
        var a = Args.Parse("faults", argv, [.. Common, "port=v", "dry-run=f", "eeprom=v", "in=v"]);
        if (a.Flag("dry-run"))
        {
            P("Dry run, nothing sent. Telegram (K-Line/DS2):");
            P($"  04 01: {Hex.Upper(Device.FaultFrame(1))}");
            P("Expected: 6A ll A0 n (code status)*n XOR. A2 = no diagnostic session.");
            return 0;
        }
        List<Fault> faults;
        string where;
        if (a.Str("eeprom") is { } ee)
        {
            var raw = File.ReadAllBytes(ee);
            faults = Device.FaultsFromMemory(raw.AsSpan(Math.Min(0x200, raw.Length), Math.Clamp(raw.Length - 0x200, 0, 0x1E)));
            where = $"{ee} from $3200";
        }
        else if (a.Str("in") is { } bk)
        {
            faults = Device.FaultsFromBlocks(CodingFiles.Load(bk)) ?? throw new ArgumentException("Blocks 10/11 are missing in the backup.");
            where = $"{bk}, blocks 10/11";
        }
        else
        {
            using var link = OpenLink(a);
            faults = Device.ReadFaults(link);
            where = link.Port;
        }
        P($"Fault memory ({where}): {faults.Count} entr{(faults.Count == 1 ? "y" : "ies")}");
        foreach (var f in faults)
            P($"  Code {X(f.Code)}  {(f.Active ? "present" : "stored")}, {f.Count}x  - {f.Text}");
        P(Device.FaultCrcHint(faults));
        return 0;
    }

    static int LiveRecord(List<string> argv)
    {
        var a = Args.Parse("live-record", argv, [.. Common, "in=v", "record=v", "coeff=v", "from=v", "max-gain-db=v",
                                                 "dry-run=f", "port=v", "yes=f", "fs=v"]);
        string src = a.Need("in", "live-record");
        int record = a.Int("record") ?? throw new Args.UsageException("live-record: the argument --record is required");
        if (a.Has("coeff") && a.Has("from")) throw new Args.UsageException("live-record: --coeff and --from exclude each other");
        a.OneOf("live-record", "dry-run", "port");
        double fs = Fs(a);
        var blocks = CodingFiles.Load(src);
        var (i, srcByte, orig) = Live.RecordData(blocks, record);
        var origCoeffs = Bank.FilterCoeffs(blocks, i);
        Coeffs newCoeffs;
        string what;
        if (a.Str("coeff") is { } cs)
        {
            var v = cs.Split(',').Select(x => Args.ParseDouble("coeff", x.Trim())).ToList();
            if (v.Count != 5) throw new ArgumentException("--coeff needs five values b0,b1,b2,a1,a2.");
            newCoeffs = Coeffs.From(v);
            what = "own coefficients";
        }
        else if (a.Str("from") is { } mod)
        {
            var mblocks = CodingFiles.Load(mod);
            var (_, msrc, _) = Live.RecordData(mblocks, i);
            if (msrc != srcByte)
                throw new ArgumentException($"Source of record {i} differs ({X(msrc)} instead of {X(srcByte)}); " +
                                            "live-record does not change routing (use live-bank).");
            newCoeffs = Bank.FilterCoeffs(mblocks, i);
            what = $"record {i} from {mod}";
        }
        else
        {
            newCoeffs = origCoeffs;
            what = "stored record (return path)";
        }
        // the return path only sends what is stored anyway: no gain limit
        double limit = newCoeffs == origCoeffs ? double.PositiveInfinity : a.Double("max-gain-db") ?? Live.MaxGainDb;
        var (coeff, peak) = Live.RecordCheck(newCoeffs, fs, limit);
        var rec = Bank.DecodeFilters(blocks, fs)[i];
        P($"Record {i} ({Hx(rec.Eeprom, 6)}), source {X(srcByte)} ({rec.Src}), " +
          $"outputs {(rec.Outputs.Count > 0 ? List(rec.Outputs) : "-")}; send: {what}");
        Describe("bank (stored)", origCoeffs, fs);
        if (!coeff.AsSpan().SequenceEqual(orig))
            Describe("new", Coeffs.From(Enumerable.Range(0, 5).Select(k => S24.Q21(coeff, 3 * k)).ToList()), fs);
        P($"  stable, peak gain {F(peak, 1, true)} dB" + (double.IsFinite(limit) ? $" (limit {F(limit, 1, true)} dB)" : " (stored, no limit)"));
        P($"Telegram (K-Line/DS2): {Hex.Upper(Live.RecordFrame(i, srcByte, coeff))}");
        P($"MCU packet to DSP 2: {Hex.Upper(Live.RecordPacket(i, srcByte, coeff))}");
        string restore = $"{Exe} live-record --in {src} --record {i} --port {a.Str("port") ?? "COMx"} --yes";
        if (a.Flag("dry-run"))
        {
            P("Dry run, nothing sent. Return path later: " + restore);
            return 0;
        }
        if (!a.Flag("yes")) throw new ArgumentException("Sending requires --yes.");
        using var link = OpenLink(a);
        var resp = Live.SendRecordChecked(link, blocks, i, coeff, src, P);
        P($"Answer: {Hex.Upper(resp)} - sent. Valid until the next reload.");
        P("Return path: " + restore);
        return 0;
    }

    static int LiveBank(List<string> argv)
    {
        var a = Args.Parse("live-bank", argv, [.. Common, "in=v", "from=v", "restore=f", "before|vorher=v", "max-gain-db=v",
                                               "limiter|begrenzer=f", "dry-run=f", "port=v", "yes=f", "fs=v"]);
        string src = a.Need("in", "live-bank");
        a.OneOf("live-bank", "from", "restore");
        a.OneOf("live-bank", "dry-run", "port");
        double fs = Fs(a), maxGain = a.Double("max-gain-db") ?? Live.MaxGainDb;
        var baseData = CodingFiles.Load(src);
        LivePlan plan;
        string what;
        if (a.Flag("restore"))
        {
            var cur = a.Str("before") is { } b ? CodingFiles.Load(b) : null;
            plan = Live.BankPlan(baseData, baseData, cur, fs, maxGain, true, full: cur == null);
            what = $"return path: {src}" + (a.Str("before") is { } bb ? $" (before {bb})" : " (all parts)");
        }
        else
        {
            var target = CodingFiles.Load(a.Str("from")!);
            plan = Live.BankPlan(baseData, target, null, fs, maxGain, a.Flag("limiter"));
            what = $"{a.Str("from")} against {src}";
        }
        P($"Live bank - {what}: {plan.Steps.Count} telegram(s)");
        foreach (var n in plan.Notes) P("  " + n);
        foreach (var s in plan.Steps) P($"  {s.Text}: {Hex.Upper(s.Frame)}");
        string restore = $"{Exe} live-bank --in {src} --restore" + (a.Str("from") is { } m ? $" --before {m}" : "")
                         + $" --port {a.Str("port") ?? "COMx"} --yes";
        if (a.Flag("dry-run"))
        {
            P("Dry run, nothing sent. Return path later: " + restore);
            return 0;
        }
        if (plan.Steps.Count == 0)
        {
            P("Nothing to send.");
            return 0;
        }
        if (!a.Flag("yes")) throw new ArgumentException("Sending requires --yes.");
        using (var link = OpenLink(a)) Live.BankSend(link, baseData, plan, src, P);
        P("Sent. Valid until the next filter reload (restart, 1C 12 01).");
        if (!a.Flag("restore")) P("Return path: " + restore);
        return 0;
    }

    static int Write(List<string> argv)
    {
        var a = Args.Parse("write", argv, [.. Common, "in=v", "port=v", "dry-run=f", "verify-against=v", "blocks=v",
                                           "no-crc=f", "no-readback=f", "yes=f"]);
        var blocks = CodingFiles.Load(a.Need("in", "write"));
        if (!a.Flag("dry-run") && a.Str("port") == null && S.Port == null)
            throw new Args.UsageException("give --port or --dry-run");
        if (a.Str("blocks") is { } spec) blocks = blocks.Subset(Ds2.ParseRanges(spec));
        if (blocks.Count == 0) throw new Fail("No blocks to write.");
        P($"{blocks.Count} blocks, {blocks.Blocks.Sum(kv => kv.Value.Length)} data bytes");
        var r = Bank.CheckCrc(blocks);
        if (r == null) P("Filter bank CRC: range 0x47-0x7D incomplete, not checked.");
        else if (r.Value.Calc == r.Value.Stored) P($"Filter bank CRC: {Hx(r.Value.Stored, 6)} OK.");
        else if (a.Flag("no-crc"))
        {
            P($"Filter bank CRC: stored {Hx(r.Value.Stored, 6)}, correct would be {Hx(r.Value.Calc, 6)} - NOT fixed.");
            P("  WARNING: the device will run in limp mode.");
        }
        else
        {
            var (o, n) = Bank.FixCrc(blocks)!.Value;
            P($"Filter bank CRC: {Hx(o, 6)} -> {Hx(n, 6)} fixed (0x7D0E/0x7D0F).");
        }
        bool verify = !a.Flag("no-readback");
        if (a.Flag("dry-run"))
        {
            var link = new DryLink();
            link.Transact(Ds2.Build(Ds2.CmdIdent));
            link.Transact(Ds2.Build(Ds2.CmdIdent));
            Device.WriteAll(link, blocks, verify, _ => { });
            Device.Finish(link, _ => { });
            var stream = link.Sent.SelectMany(x => x).ToArray();
            P($"Generated frame sequence: {link.Sent.Count} frames, {stream.Length} bytes");
            if (a.Str("verify-against") is { } va)
            {
                var refb = File.ReadAllBytes(va);
                if (stream.AsSpan().SequenceEqual(refb)) P("Compared with capture: BYTE-IDENTICAL");
                else
                {
                    var (x, y) = (Ds2.SplitFrames(stream), Ds2.SplitFrames(refb));
                    P($"Compare: {x.Count} vs {y.Count} frames");
                    for (int i = 0; i < Math.Min(x.Count, y.Count); i++)
                        if (!x[i].AsSpan().SequenceEqual(y[i]))
                        {
                            P($"  first difference at frame {i}:");
                            P("    generated: " + Hex.Of(x[i]));
                            P("    capture  : " + Hex.Of(y[i]));
                            break;
                        }
                }
            }
            return 0;
        }
        if (!a.Flag("yes"))
        {
            P("\nThis writes the coding data to the device.");
            Console.Write("Continue? [yes/no] ");
            if ((Console.ReadLine() ?? "").Trim().ToLowerInvariant() is not ("ja" or "j" or "yes" or "y"))
            {
                P("Cancelled.");
                return 0;
            }
        }
        using (var link = OpenLink(a))
        {
            try
            {
                P("Device: " + (Device.Identify(link).Str("sachnummer") ?? "?"));
                Device.Identify(link);
                Device.WriteAll(link, blocks, verify, P);
                Device.Finish(link, P);
                P("\nDone. Device was reset.");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"\nERROR: {e.Message}");
                Console.Error.WriteLine("The device may be in an incomplete state. Repeat the write with the original data.");
                return 1;
            }
        }
        return 0;
    }

    static int Decode(List<string> argv)
    {
        var a = Args.Parse("decode", argv, "in=v", "fs=v");
        double fs = Fs(a);
        var blocks = CodingFiles.Load(a.Need("in", "decode"));
        var r = Bank.CheckCrc(blocks) ?? throw new ArgumentException("Filter bank incomplete.");
        P($"Filter bank CRC: {X(r.Calc, 4)} / {X(r.Stored, 4)} -> {(r.Calc == r.Stored ? "OK" : "MISMATCH")}");
        P($"fs = {G(fs)} Hz (crystal 11.2896 MHz = 44.1 kHz); Q = pole quality.");
        P("Address = block:offset, not a proven physical EEPROM address.");
        P("Menu profile from the data: " + Firmware.OfflineProfile(blocks).Summary());
        var variant = Bank.DetectVariant(blocks);
        var vehicle = Mapping.VehicleFromCoding(blocks);
        var mapping = Mapping.Load(S.MappingPath);
        P($"C02 filter bank: {variant ?? "none (own or edited bank)"}; vehicle from the coding: {vehicle ?? "?"}");
        if (vehicle != null && Mapping.SpeakerChannels(mapping, vehicle).Count > 0)
        {
            var (n, res, _) = Mapping.VehicleFit(blocks, mapping, vehicle);
            P($"Match with pin-out {vehicle}: {n} of 10 outputs unique (suggestion, side A assumed left):");
            foreach (var (k, (pins, name)) in res) P($"  Output {k,2} -> pins {pins,-6} {name}");
        }
        var labels = Mapping.OutputLabels(blocks, mapping, vehicle, fs).ToDictionary(x => x.Output);
        P("\nSignal graph DSP 2 (role = interpretation of the coding)");
        foreach (var o in Bank.SignalGraph(blocks))
        {
            var chain = o.Chain.Count > 0 ? string.Join(" -> ", o.Chain.Select(n => $"bq{n}")) : "-";
            var lag = o.Lag.Count > 0 ? $"  1-frame lag at {List(o.Lag)}" : "";
            var x = labels[o.Output];
            var band = x.Band is { } bd ? $"{F(bd.Lo, 0)}-{F(bd.Hi, 0)} Hz" : "";
            var extra = string.Join(' ', new[] { string.IsNullOrEmpty(x.Pin) ? "" : $"Pin {x.Pin}", Names.Display(x.Speaker) }
                                         .Where(s => !string.IsNullOrEmpty(s)));
            P($"  Output {o.Output,2} SDO{o.Line} slot {o.Slot}: {Names.Display(x.Role),-15} {band,-14} " +
              $"{Names.Display(o.Source.Text),-10} {chain}{lag}" + (extra.Length > 0 ? $"  [{extra}]" : ""));
        }
        var outs = Bank.RecordOutputs(blocks);
        var unused = Enumerable.Range(0, outs.Length).Where(n => outs[n].Count == 0).ToList();
        P($"  Records on no output path (edits have no effect): {(unused.Count > 0 ? List(unused) : "-")}");
        if (Timing.RearDelay(blocks, fs) is { } hd)
        {
            var srcTxt = hd.SumFront switch { true => "word 0/1, undelayed", false => "word 2/3, delayed", null => "unknown, block 42 missing" };
            P($"  Rear delay 45:05 = ${X(hd.Value)}" + (hd.Clamped ? $" (clamped to ${X(Timing.HeckdelayMax)})" : "")
              + $": {hd.Samples} samples = {F(hd.Ms, 3)} ms = {F(hd.M * 100, 1)} cm path, on outputs "
              + (hd.Outputs.Count > 0 ? string.Join(", ", hd.Outputs) : "-") + $"; sum path reads {srcTxt}");
        }
        foreach (var (section, records) in new[]
                 {
                     ("Main records (tag 1 not transferred, source = tag 2)", Bank.DecodeFilters(blocks, fs)),
                     ("Biquads without source byte", Bank.DecodeTailFilters(blocks, fs)),
                 })
        {
            P("\n" + section);
            foreach (var f in records)
            {
                var tag = f.Tag is { } t ? $"{X(t.Tag1)} {f.Src,-5}" : $"{Names.Display(f.Role),-10}";
                var o = f.Outputs.Count > 0 ? string.Join(',', f.Outputs) : "-";
                var an = f.Analysis;
                var freq = an.F0 is { } f0 ? F(f0, 2) : "-";
                var q = an.Q is { } qq ? F(qq, 3) : "-";
                var gain = an.Type == FilterType.PeakEq ? F(an.Gain, 2, true) : "-";
                var cs = string.Join(' ', f.Coeff.ToArray().Select(v => F(v, 9, true)));
                P($"{f.N,2} {X(f.Eeprom >> 8)}:{X(f.Eeprom & 255)} {tag} -> {o,-5} {an.Type.Display(),-12} f0={freq,9} " +
                  $"Q_pole={q,6} EQ_dB={gain,6} stable={Bool(an.Stable)} [{cs}]");
            }
        }
        var b = Bank.BassPath(blocks)!.Value;
        P($"\nBass branch (active with control bit 13 only): input level {F(b.Gain, 6, true)}, " +
          $"added to outputs {b.Targets.Item1} and {b.Targets.Item2}");
        if (Target1.Params(blocks, fs) is { } t1)
        {
            P("\nDSP 1 / surround (manufacturer blocks 12..1A, read-only):");
            P("  Lines Y:$AC..: " + string.Join(", ", t1.Lines.Select(x => $"{x.Samples} ({F(x.Ms, 0)} ms)")));
            P("  Diffusors Y:$B8..: " + string.Join(", ", t1.Diffusors.Select(x => F(x.Value, 3))));
            foreach (var p in t1.Presets)
                P($"  Preset {p.Name,-22} damping {F(p.Damp1, 3)}/{F(p.Damp2, 3)}  mix {string.Join(" / ", p.Mix.Select(m => F(m, 2)))}  " +
                  $"line 0 {p.Line0} ({F(p.Line0Ms, 0)} ms)");
            foreach (var st in t1.Steps)
            {
                var vals = string.Join(' ', new[] { st.DryFront, st.DryRear, st.WetFront, st.WetRear }
                    .Select(v => v != 0 ? F(Target1.Db20(v), 1, true).PadLeft(6) : "   off"));
                P($"  Step {st.Step}: dry f/r, wet f/r [dB] {vals}   Y:$AA {F(st.Effect, 2)}");
            }
        }
        P("\nDAC volume from 73:00 (converters, not DSP):");
        foreach (var c in Bank.DacLevels(blocks))
            P($"  Converter {c.Chip} register {c.Reg}: {X(c.Raw, 4)}  {(c.Db != 0 ? $"-{c.Db} dB" : "0 dB")}");
        return 0;
    }

    static int TestSet(List<string> argv)
    {
        var a = Args.Parse("testset", argv, "in=v", "out=v", "mode=v", "vehicle=v", "fs=v");
        var blocks = CodingFiles.Load(a.Need("in", "testset"));
        var outDir = a.Need("out", "testset");
        var mode = a.Str("mode") ?? "solo";
        if (!Bank.TestModes.Contains(mode)) throw new Args.UsageException($"testset: --mode: invalid choice: '{mode}'");
        if (Bank.Stream(blocks) == null) throw new ArgumentException("Filter bank 0x47-0x7D incomplete.");
        var r = Bank.CheckCrc(blocks)!.Value;
        if (r.Calc != r.Stored) throw new ArgumentException("CRC of the base state is wrong; check it first.");
        foreach (var f in Mapping.WriteTestSet(blocks, outDir, mode, Mapping.Load(S.MappingPath),
                                               a.Str("vehicle") ?? Bank.DetectVariant(blocks), Fs(a)))
            P("Written: " + f);
        P("\nWrite the original file back after the test.");
        return 0;
    }

    static int Patch(List<string> argv)
    {
        var a = Args.Parse("patch", argv, "in=v", "out=v", "attenuate=m", "attenuate-output=m", "invert=m", "dac-db=m",
                           "rear-delay-ms|heckdelay-ms=v", "fs=v", "db=v", "force=f", "mute-pair=m");
        var blocks = CodingFiles.Load(a.Need("in", "patch"));
        var outBase = a.Need("out", "patch");
        double fs = Fs(a), db = a.Double("db") ?? -20.0;
        if (Bank.Stream(blocks) == null) throw new Fail("Range 0x47-0x7D incomplete; no edit possible.");
        if (a.Has("mute-pair")) throw new ArgumentException("--mute-pair removed; use --dac-db for converter levels.");
        var baseline = blocks.Clone();
        var rows = Bank.DecodeFilters(blocks);
        var recs = new Dictionary<int, int>();
        foreach (var f in rows)
            if (f.Type != FilterType.Empty && f.Tag is { } t) recs[t.Src] = f.N;
        var did = new List<string>();

        foreach (var spec in a.All("attenuate"))
        {
            int slot = Args.ParseHex("attenuate", spec);
            if (!recs.TryGetValue(slot, out int n)) throw new Fail($"Source {X(slot)} does not occur in this data.");
            if (rows[n].Outputs.Count == 0 && !a.Flag("force"))
                throw new Fail($"Record {n} (source {X(slot)}) is on no output path; attenuation would have no effect. --force overrides.");
            Bank.SetFilterAttenuation(blocks, n, db, baseline);
            did.Add($"Record {n} (source {X(slot)}, output {(rows[n].Outputs.Count > 0 ? string.Join(',', rows[n].Outputs) : "-")}) " +
                    $"attenuated to {G(db)} dB");
        }
        foreach (var ks in a.All("attenuate-output"))
        {
            int k = Args.ParseInt("attenuate-output", ks);
            int n = Bank.AttenuateOutput(blocks, k, db, baseline);
            did.Add($"Output {k} attenuated to {G(db)} dB via record {n}");
        }
        foreach (var ks in a.All("invert"))
        {
            int k = Args.ParseInt("invert", ks);
            var n = Bank.InvertOutput(blocks, k, baseline, !Bank.OutputInverted(blocks, baseline, k));
            did.Add($"Output {k} polarity " + (Bank.OutputInverted(blocks, baseline, k) ? "inverted" : "normal") + $" via record {n?.ToString() ?? "None"}");
        }
        foreach (var spec in a.All("dac-db"))
        {
            int eq = spec.IndexOf('=');
            string ks = eq < 0 ? spec : spec[..eq], dbs = eq < 0 ? "" : spec[(eq + 1)..];
            int k = Args.ParseInt("dac-db", ks);
            double d = Args.ParseDouble("dac-db", dbs);
            Bank.SetDacAttenuation(blocks, k, d);
            did.Add($"Converter channel {k} set to -{G(d)} dB");
        }
        if (a.Double("rear-delay-ms") is { } ms)
        {
            int v = Timing.SetHeckdelay(blocks, ms, fs);
            int s = Timing.HeckdelaySamples(v);
            did.Add($"Rear delay 45:05 = ${X(v)}: {s} samples = {F(s * 1000 / fs, 3)} ms");
        }
        if (did.Count == 0)
            throw new Fail("Nothing to do - give --attenuate, --attenuate-output, --invert, --dac-db or --rear-delay-ms.");
        if (Bank.RoutingChanged(blocks, baseline)) throw new InvalidOperationException("Internal error: routing was changed.");
        foreach (var d in did) P(d);
        var (o, nw) = Bank.FixCrc(blocks)!.Value;
        P($"Filter bank CRC: {Hx(o, 6)} -> {Hx(nw, 6)}");
        foreach (var f in CodingFiles.Save(outBase, blocks, S.SaveFormats)) P("Written: " + f);
        P("\nTo undo, write the original file again.");
        return 0;
    }

    static int ModBuild(List<string> argv)
    {
        var a = Args.Parse("mod-build", argv, "base=v", "out=v", "list=f");
        if (a.Flag("list"))
        {
            foreach (var p in ModPatch.BuiltIn)
                P($"{p.Id}\n  {p.Summary}\n  base SHA-256   {p.BaseSha256}\n  result SHA-256 {p.ResultSha256}\n" +
                  $"  {p.LiteralBytes} bytes mod code, {p.CopiedBytes} bytes copied within the base\n");
            return 0;
        }
        var basePath = a.Str("base") ?? throw new Args.UsageException("mod-build: the argument --base is required");
        var raw = File.ReadAllBytes(basePath);
        var fits = ModPatch.ForBase(raw);
        if (fits.Count == 0)
            throw new Fail($"No built-in mod fits {basePath} (SHA-256 {FlashImage.Sha256(raw)[..16]}...). Supported bases: " +
                           string.Join(", ", ModPatch.BuiltIn.Select(p => p.BaseName).Distinct()) + " (unmodified flash read).");
        var patch = fits[0];
        var img = patch.Apply(raw);
        var outPath = a.Str("out") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(basePath))!,
                                                    Path.GetFileNameWithoutExtension(basePath) + $"_Mod{patch.Version}_{patch.ResultCrc}.bin");
        if (File.Exists(outPath)) throw new Fail($"{outPath} exists; choose another --out.");
        File.WriteAllBytes(outPath, img);
        P(patch.Summary);
        P($"Written: {outPath}\nSHA-256 {patch.ResultSha256} (verified), flash CRC {patch.ResultCrc}");
        P($"Next: {Exe} flash --image \"{outPath}\" --port COMx [--in-car|--bench]   (keep the original read as the way back)");
        return 0;
    }

    static int Flash(List<string> argv)
    {
        var a = Args.Parse("flash", argv, "port=v", "image=v", "kernels=v", "other-image|anderes-abbild=f", "keep-loader=f",
                           "recovery=f", "verify-only|nur-pruefen=f", "expect|erwarte=v", "force|erzwingen=f",
                           "all-packets|alle-pakete=f", "yes=f", "baud=v", "parity=v", "gap=v", "in-car=f", "bench=f");
        if (a.Flag("in-car") && a.Flag("bench")) throw new Fail("--in-car and --bench exclude each other.");
        var imagePath = a.Str("image") ?? S.OriginalImagePath;
        if (string.IsNullOrWhiteSpace(imagePath)) throw new Args.UsageException("flash: --image FILE is required (or Paths.OriginalImage in the settings)");
        var target = Flasher.LoadTarget(imagePath, a.Flag("other-image"));
        var kernels = Flasher.LoadKernels(a.Str("kernels") ?? S.KernelDir);
        bool Confirm(string text)
        {
            P("\n" + text);
            if (a.Flag("yes")) return true;
            Console.Write("Type FLASH to continue: ");
            return (Console.ReadLine() ?? "").Trim().ToUpperInvariant() is "FLASH" or "FLASHEN";
        }
        // default: bench connection (INPA adapter on the amplifier K-Bus); --in-car: DS2 over the K-Line, gatewayed by the
        // instrument cluster (reading about 98 s per page there; erase and program in the car not yet proven)
        var transport = a.Flag("in-car") ? Transport.InCar : Transport.Bench;
        P($"Connection: {(transport == Transport.InCar ? "In-Car (DS2 over K-Line, via instrument cluster)" : "Bench (K-Bus adapter)")}");
        using var link = S.OpenLink(S.Line(a.Str("port"), a.Int("baud"), a.Str("parity"), a.Double("gap")), transport);
        try
        {
            var f = new Flasher(link, target, kernels, S.FlashLogDir, a.Flag("recovery"), a.Str("expect"), a.Flag("keep-loader"), Confirm)
            {
                SkipFF = !a.Flag("all-packets"),
                Force = a.Flag("force"),
            };
            return f.Run(a.Flag("verify-only")) ? 0 : 1;
        }
        catch (FlashException)
        {
            return 2;
        }
    }

    static int Config(List<string> argv)
    {
        var a = Args.Parse("config", argv, "init=f", "path=v");
        if (a.Flag("init"))
        {
            var path = a.Str("path") ?? Path.Combine(AppContext.BaseDirectory, AppSettings.FileName);
            if (File.Exists(path)) throw new Fail($"{path} exists; not overwritten.");
            File.WriteAllText(path, AppSettings.DefaultJson + "\n", new UTF8Encoding(false));
            P("Written: " + path);
            return 0;
        }
        P($"Settings file : {S.SourceFile ?? "(none, defaults)"}");
        P($"Root          : {S.RootDir}");
        P($"Port          : {S.Port ?? "-"}  {S.Transport}, {S.Baud} {S.Parity}, timeout {G(S.TimeoutSeconds)} s, gap {G(S.GapSeconds)} s");
        P($"Backups       : {S.BackupDir}");
        P($"Live log      : {S.LiveLogPath}");
        P($"Mapping       : {S.MappingPath}{(File.Exists(S.MappingPath) ? "" : "  (missing, defaults)")}");
        P($"Original image: {S.OriginalImagePath}{(File.Exists(S.OriginalImagePath) ? "" : "  (missing)")}");
        P($"Flash logs    : {S.FlashLogDir}");
        P($"Kernels       : {S.KernelDir ?? "embedded"}");
        P($"Save formats  : {string.Join(", ", S.SaveFormats)}; fs {G(S.Fs)} Hz");
        return 0;
    }
}
