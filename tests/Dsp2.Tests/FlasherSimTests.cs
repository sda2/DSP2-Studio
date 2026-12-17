using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Dsp2.Core;

namespace Dsp2.Tests;

/// <summary>Simulated device of the Python suite (analysis/flash_device_sim.py, kernels run in the
/// instruction model), reached through dotnet/tools/flash_sim_server.py. One process per test.</summary>
public sealed class SimDevice : ILink
{
    readonly Process _p;
    public string Port => "SIM";
    public string Key => "SIM";

    public SimDevice(string flash, string? ident = null, bool noisy = false)
    {
        var psi = new ProcessStartInfo("python", $"-u \"{Path.Combine(Ref.Root, "dotnet", "tools", "flash_sim_server.py")}\"")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
        };
        _p = Process.Start(psi) ?? throw new InvalidOperationException("python not started");
        Cmd($"NEW\t{flash}\t{ident ?? "-"}" + (noisy ? "\tNOISY" : ""));
    }

    public string Cmd(string line)
    {
        _p.StandardInput.WriteLine(line);
        var r = _p.StandardOutput.ReadLine() ?? throw new InvalidOperationException("simulator ended");
        if (r.StartsWith("ERR")) throw new InvalidOperationException("simulator: " + r);
        return r;
    }

    public byte[] Transact(byte[] frame, TimeSpan? timeout = null)
    {
        var r = Cmd("T\t" + Convert.ToHexStringLower(frame));
        if (r.StartsWith("OK ")) return Convert.FromHexString(r[3..]);
        if (r.StartsWith("TIMEOUT")) throw new Ds2TimeoutException(r[8..]);
        var parts = r.Split(' ');                // NEG code frame
        var f = Convert.FromHexString(parts[2]);
        throw new NegativeResponseException(Convert.ToByte(parts[1], 16), f, "Negative K-Bus answer: " + Hex.Of(f));
    }

    public void Set(string name, string value) => Cmd($"SET\t{name}\t{value}");
    public void PowerCycle() => Cmd("POWER");
    public void Xor(int offset, int mask) => Cmd($"XOR\t{offset}\t{mask}");
    public JsonObject State() => JsonNode.Parse(Cmd("STATE"))!.AsObject();
    public string Mode => State()["mode"]!.ToString();
    public List<(string Mode, string Cmd)> Commands
        => State()["commands"]!.AsArray().Select(x => (x![0]!.ToString(), x[1]!.ToString())).ToList();

    public byte[] Flash()
    {
        var tmp = Path.GetTempFileName();
        try
        {
            Cmd($"DUMP\t{tmp}");
            return File.ReadAllBytes(tmp);
        }
        finally { File.Delete(tmp); }
    }

    public void Dispose()
    {
        try { _p.StandardInput.Close(); _p.WaitForExit(5000); } catch { }
        if (!_p.HasExited) _p.Kill();
        _p.Dispose();
    }
}

public abstract class FlasherSimBase : IDisposable
{
    protected static readonly string Results = Path.Combine(Ref.Root, "analysis", "results");
    protected static readonly string BenchFlash = Path.Combine(Ref.Root, "firmware", "DSP2_9138102_MC9S12DT256_0L01Y_FLASH.bin");
    protected static readonly string Delay = Path.Combine(Results, "delay_prototype_2026-10-27", "bench_delay_EXPERIMENTAL.bin");
    protected static readonly string KernelsX = Path.Combine(Results, "kline_ram_kernels_ohne_xcheck_2026-12-02");
    protected static readonly string KernelsOrig = Path.Combine(Results, "kline_ram_kernels_2026-10-28");
    protected static readonly string KernelsFprot = Path.Combine(Results, "kline_ram_kernels_fprot_2026-12-03");
    protected static readonly string Car = Path.Combine(Ref.Root, "firmware", "DSP2_9125751_HW04_SW02_DI06_CI02_Flash_repariert.bin");
    protected static readonly string Mod02 = Path.Combine(Results, "delay_mod_0.2_rxguard_2026-12-03", "bench_delay_EXPERIMENTAL.bin");
    protected static readonly string ModCi02 = Path.Combine(Results, "delay_mod_0.2_ci02_2026-12-03", "bench_delay_EXPERIMENTAL.bin");
    protected const string CarIdent = "891257510402061321060902";

    protected readonly string Tmp = Directory.CreateTempSubdirectory("dsp2flash_").FullName;
    protected readonly List<string> Lines = new();

    protected Flasher Make(ILink dev, FlashTarget target, string kernels, bool recovery = false, string? expect = null,
                           bool keepLoader = false, Func<string, bool>? confirm = null)
        => new(dev, target, Flasher.LoadKernels(kernels), Tmp, recovery, expect, keepLoader, confirm ?? (_ => true),
               log: Lines.Add, sleep: _ => { })
        { ResetWait = TimeSpan.Zero };

    protected JsonObject Protocol()
        => JsonNode.Parse(File.ReadAllText(Directory.GetFiles(Tmp, "flash_*.json").Order().First()))!.AsObject();

    protected static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    public void Dispose()
    {
        try { Directory.Delete(Tmp, true); } catch { }
    }
}

[Trait("Category", "Sim")]
public sealed class FlasherSimTests : FlasherSimBase
{
    static readonly byte[] Original = File.ReadAllBytes(BenchFlash);
    static readonly FlashTarget Target = Flasher.LoadTarget(BenchFlash);

    Flasher F(SimDevice d, string? kernels = null, bool recovery = false, Func<string, bool>? confirm = null)
        => Make(d, Target, kernels ?? KernelsX, recovery, confirm: confirm);

    [ResearchFact]
    public void DelayToOriginalFromApplication()
    {
        using var dev = new SimDevice(Delay);
        Assert.True(F(dev).Run());
        Assert.Equal(Original, dev.Flash());
        Assert.Equal("app", dev.Mode);
        var p = Protocol();
        Assert.Equal("passed", p["ergebnis"]!.ToString());
        Assert.Equal("Written via DS2, verified via K-Bus", p["bezeichnung"]!.ToString());
        Assert.Equal(0, p["abweichende_bytes"]!.GetValue<int>());
        Assert.Equal("3DC3", p["crc_berechnet"]!.ToString());
        Assert.Equal("3DC3", p["crc_gespeichert"]!.ToString());
        var names = Directory.GetFiles(Tmp).Select(x => Path.GetFileName(x).Split("_2")[0]).ToHashSet();
        Assert.Subset(names, new HashSet<string> { "flash_vorher", "flash_nachher", "codierung_vorher" });
    }

    [ResearchFact]
    public void ForeignAnswersSingleRead()
    {
        using var dev = new SimDevice(Delay, noisy: true);
        Assert.True(F(dev).Run());
        Assert.Equal(Original, dev.Flash());
        Assert.Contains(Lines, x => x.Contains("3A:A3A0: corrected in strict pass 1"));
        Assert.Contains(Lines, x => x.Contains("1 block(s) differ from the target"));
        Assert.True(dev.State()["reads"]!.GetValue<int>() < 4096 + 257 + 2 * 3839 + 257 + 4096 + 50);
    }

    [ResearchFact]
    public void OriginalKernelsRefusedInApplicationWithoutFlashChange()
    {
        using var dev = new SimDevice(Delay);
        var e = Assert.Throws<FlashException>(() => F(dev, KernelsOrig).Run());
        Assert.Contains("AF", e.Message);
        Assert.Equal(File.ReadAllBytes(Delay), dev.Flash());
        Assert.Equal("loader", dev.Mode);
        dev.PowerCycle();
        Assert.Equal("app", dev.Mode);
    }

    [ResearchFact]
    public void PowerLossThenRecovery()
    {
        using var dev = new SimDevice(Delay);
        dev.Set("power_fail_after", "700");
        var e = Assert.Throws<FlashException>(() => F(dev).Run());
        Assert.Contains("--recovery", e.State);
        dev.PowerCycle();
        Assert.Equal("loader", dev.Mode);
        dev.Set("power_fail_after", "none");
        Lines.Clear();
        // recovery: no ident possible, so the part number must be given
        Assert.True(Make(dev, Target, KernelsX, recovery: true, expect: "9.138.102").Run());
        Assert.Equal(Original, dev.Flash());
    }

    [ResearchFact]
    public void RecoveryWithoutExpectedPartIsRefused()
    {
        using var dev = new SimDevice(Delay);
        Assert.Throws<ArgumentException>(() => Make(dev, Target, KernelsX, recovery: true));
    }

    [ResearchFact]
    public void LostReplyResendsIdenticalPacket()
    {
        using var dev = new SimDevice(Delay);
        dev.Set("drop_reply", "5,1234");
        Assert.True(F(dev).Run());
        Assert.Equal(Original, dev.Flash());
        Assert.Equal(2, Lines.Count(x => x.Contains("resending identical packet")));
    }

    [ResearchFact]
    public void WrongDeviceWritesNothing()
    {
        using var dev = new SimDevice(Delay, CarIdent);
        Assert.Throws<FlashException>(() => Make(dev, Target, KernelsX, expect: "9.138.102").Run());
        Assert.DoesNotContain(dev.Commands, c => c.Cmd.StartsWith("1c") || c.Cmd.StartsWith("07"));
        Assert.Equal(File.ReadAllBytes(Delay), dev.Flash());
    }

    [ResearchFact]
    public void ForeignDeviceWithoutExpectIsRefusedByLoaderCheck()
    {
        // expect = null accepts any part number before; a CI02 device (own loader) must still not get
        // the complete bench image: the loader comparison refuses without --keep-loader, nothing written
        using var dev = new SimDevice(Car, CarIdent);
        var e = Assert.Throws<FlashException>(() => F(dev, KernelsFprot).Run());
        Assert.Contains("--keep-loader", e.Message);
        Assert.DoesNotContain(dev.Commands, c => c.Cmd.StartsWith("1c") || c.Cmd.StartsWith("07"));
        Assert.Equal(File.ReadAllBytes(Car), dev.Flash());
    }

    [ResearchFact]
    public void UploadReadbackMismatchStopsBeforeErase()
    {
        using var dev = new SimDevice(Delay);
        dev.Set("corrupt_upload", 0x1A10.ToString());
        var e = Assert.Throws<FlashException>(() => F(dev).Run());
        Assert.Equal("unchanged", e.State);
        Assert.DoesNotContain(("app", "1c31"), dev.Commands);
        Assert.Equal(File.ReadAllBytes(Delay), dev.Flash());
    }

    [ResearchFact]
    public void DeclinedConfirmationWritesNothing()
    {
        using var dev = new SimDevice(Delay);
        Assert.Throws<FlashException>(() => F(dev, confirm: _ => false).Run());
        Assert.DoesNotContain(dev.Commands, c => c.Cmd is "1c30" or "1c31" or "07f0");
    }

    [ResearchFact]
    public void AlreadyOriginalIsNotRewritten()
    {
        using var dev = new SimDevice(BenchFlash);
        Assert.True(F(dev).Run());
        Assert.DoesNotContain(dev.Commands, c => c.Cmd is "1c30" or "1c31");
        Assert.Equal("Not written, verified via K-Bus", Protocol()["bezeichnung"]!.ToString());
    }
}

[Trait("Category", "Sim")]
public sealed class CrossflashSimTests : FlasherSimBase
{
    static readonly byte[] CarImg = File.ReadAllBytes(Car);
    static readonly FlashTarget Target = Flasher.LoadTarget(Mod02, allowOther: true);

    [ResearchFact]
    public void CrossflashKeepsDeviceLoader()
    {
        using var dev = new SimDevice(Car, CarIdent);
        Assert.True(Make(dev, Target, KernelsFprot, expect: "9.125.751", keepLoader: true).Run());
        var mask = Flasher.AppMask();
        var mod = File.ReadAllBytes(Mod02);
        var flash = dev.Flash();
        for (int i = 0; i < FlashImage.FileSize; i++)
            Assert.True(flash[i] == (mask[i] ? mod[i] : CarImg[i]), $"byte {i:X6}");
        Assert.Equal(Flasher.LoaderSha(CarImg), Flasher.LoaderSha(flash));
        Assert.Equal(0xC1CA, FlashImage.StoredCrc(flash));
        Assert.Contains("loader_behalten", Protocol()["schritte"]!.AsArray().Select(s => s!["schritt"]!.ToString()));
    }

    [ResearchFact]
    public void CrossflashWithoutExpectKeepsPartNumber()
    {
        // Studio path: expect = null, the device keeps 9.125.751 because the loader (ident area) stays
        using var dev = new SimDevice(Car, CarIdent);
        Assert.True(Make(dev, Target, KernelsFprot, keepLoader: true).Run());
        Assert.Equal(Flasher.LoaderSha(CarImg), Flasher.LoaderSha(dev.Flash()));
    }

    [ResearchFact]
    public void WithoutKeepLoaderRefused()
    {
        using var dev = new SimDevice(Car, CarIdent);
        var e = Assert.Throws<FlashException>(() => Make(dev, Target, KernelsFprot, expect: "9.125.751").Run());
        Assert.Contains("--keep-loader", e.Message);
        Assert.Equal(CarImg, dev.Flash());
    }

    [ResearchFact]
    public void UnknownLoaderRefused()
    {
        using var dev = new SimDevice(Car, CarIdent);
        dev.Xor(Flasher.Offset(0x3F, 0xA800), 1);
        var e = Assert.Throws<FlashException>(() => Make(dev, Target, KernelsFprot, expect: "9.125.751", keepLoader: true).Run());
        Assert.Contains("not one of the analysed loaders", e.Message);
        Assert.DoesNotContain(dev.Commands, c => c.Cmd.StartsWith("1c") || c.Cmd.StartsWith("07"));
    }

    [ResearchFact]
    public void PowerLossThenRecoveryKeepsLoader()
    {
        using var dev = new SimDevice(Car, CarIdent);
        dev.Set("power_fail_after", "300");
        Assert.Throws<FlashException>(() => Make(dev, Target, KernelsFprot, expect: "9.125.751", keepLoader: true).Run());
        dev.PowerCycle();
        Assert.Equal("loader", dev.Mode);
        dev.Set("power_fail_after", "none");
        Assert.True(Make(dev, Target, KernelsFprot, recovery: true, expect: "9.125.751", keepLoader: true).Run());
        Assert.Equal(Flasher.LoaderSha(CarImg), Flasher.LoaderSha(dev.Flash()));
    }

    [ResearchFact]
    public void XcheckKernelsRefuseFprotC7WithoutFlashChange()
    {
        using var dev = new SimDevice(Car, CarIdent);
        var e = Assert.Throws<FlashException>(() =>
            Make(dev, Flasher.LoadTarget(ModCi02, allowOther: true), KernelsX, expect: "9.125.751").Run());
        Assert.Contains("AF", e.Message);
        Assert.Equal(CarImg, dev.Flash());
    }

    [ResearchFact]
    public void Ci02BasedModNeedsNoKeepLoader()
    {
        using var dev = new SimDevice(Car, CarIdent);
        Assert.True(Make(dev, Flasher.LoadTarget(ModCi02, allowOther: true), KernelsFprot, expect: "9.125.751").Run());
        Assert.Equal(File.ReadAllBytes(ModCi02), dev.Flash());
    }

    [ResearchFact]
    public void EmbeddedKernelsEqualFprotFolder()
    {
        var a = Flasher.LoadKernels();
        var b = Flasher.LoadKernels(KernelsFprot);
        Assert.Equal(b.Regions.Select(r => (r.Address, Sha(r.Data))), a.Regions.Select(r => (r.Address, Sha(r.Data))));
    }
}
