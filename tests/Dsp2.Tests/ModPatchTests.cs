using Dsp2.Core;

namespace Dsp2.Tests;

public class ModPatchTests
{
    [Fact]
    public void BuiltInPatchesCarryOnlyModCode()
    {
        Assert.Equal(2, ModPatch.BuiltIn.Count);
        foreach (var p in ModPatch.BuiltIn)
        {
            Assert.Equal("0.3", p.Version);
            Assert.Contains("rx_guard", p.Features);
            Assert.Contains("write37", p.Features);
            Assert.True(p.LiteralBytes < 600, $"{p.Id}: {p.LiteralBytes} literal bytes");
            Assert.All(p.Ops, o => Assert.InRange(o.At + o.Length, 1, FlashImage.FileSize));
            Assert.Contains(p.BaseSha256, ModPatch.KnownSha256);
            Assert.Contains(p.ResultSha256, ModPatch.KnownSha256);
        }
    }

    static (byte[] Base, ModPatch Patch, byte[] Expected) Synthetic()
    {
        var b = Enumerable.Repeat((byte)0xFF, FlashImage.FileSize).ToArray();
        for (int i = 0; i < 4096; i++) b[0x10000 + i] = (byte)(i * 7);
        b[FlashImage.CrcOffset + 2] = 0; b[FlashImage.CrcOffset + 3] = 0;
        void Fix(byte[] img) { var c = FlashImage.Crc(img); img[FlashImage.CrcOffset] = (byte)(c >> 8); img[FlashImage.CrcOffset + 1] = (byte)c; }
        Fix(b);
        var e = (byte[])b.Clone();
        Array.Copy(b, 0x10000, e, 0x20000, 300);
        byte[] code = [1, 2, 3, 4, 5];
        code.CopyTo(e, 0x30000);
        Fix(e);
        var ops = new List<PatchOp>
        {
            new(0x20000, 0x10000, 300, null), new(0x30000, null, 5, code),
            new(FlashImage.CrcOffset, null, 2, e[FlashImage.CrcOffset..(FlashImage.CrcOffset + 2)]),
        };
        var p = new ModPatch("t", "Test", "9.9", ["delay2"], "Synthetic", FlashImage.Sha256(b), FlashImage.Sha256(e),
                             FlashImage.StoredCrc(e).ToString("X4"), ops);
        return (b, p, e);
    }

    [Fact]
    public void ApplyGivesExactResult()
    {
        var (b, p, e) = Synthetic();
        Assert.Equal(e, p.Apply(b));
        Assert.Equal(305 + 2 - 300, p.LiteralBytes + p.CopiedBytes - 300);
    }

    [Fact]
    public void ApplyRefusesOtherOrAlreadyPatchedImages()
    {
        var (b, p, e) = Synthetic();
        var other = (byte[])b.Clone();
        other[0x10001] ^= 1;
        Assert.Throws<ArgumentException>(() => p.Apply(other));
        Assert.Throws<ArgumentException>(() => p.Apply(e));
        Assert.Throws<ArgumentException>(() => p.Apply(new byte[100]));
    }

    [ResearchTheory]
    [InlineData("firmware/DSP2_9138102_MC9S12DT256_0L01Y_FLASH.bin", "analysis/results/delay_mod_0.3_rxguard_2026-12-04/bench_delay_EXPERIMENTAL.bin")]
    [InlineData("firmware/DSP2_9125751_HW04_SW02_DI06_CI02_20261203_Flash.bin", "analysis/results/delay_mod_0.3_ci02_2026-12-04/bench_delay_EXPERIMENTAL.bin")]
    public void BuiltInPatchRebuildsTheFlashedMod(string basePath, string modPath)
    {
        var b = File.ReadAllBytes(Path.Combine(Ref.Root, basePath));
        var fits = ModPatch.ForBase(b);
        Assert.Single(fits);
        var img = fits[0].Apply(b);
        Assert.Equal(File.ReadAllBytes(Path.Combine(Ref.Root, modPath)), img);
        var prof = Firmware.ImageProfile(img);
        Assert.Equal("mod", prof.Kind);
        Assert.True(prof.Has("write37"));
    }
}
