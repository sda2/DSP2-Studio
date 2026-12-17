using Dsp2.Core;
using Xunit;

namespace Dsp2.Tests;

/// <summary>GAE/GAL tables, compressor, sub limiter and tone curves (research report LIMITER_GAE_2026-12-04 (not published)).</summary>
public class DynamicsTests
{
    static CodingData Bmw() => CodingFiles.Load(Path.Combine(Ref.Root, "data/device_backup/DSP2_9125751_HW04_SW02_DI06_CI02_Backup.json"));
    static byte[] Spi() => File.ReadAllBytes(Path.Combine(Ref.Root, "firmware/DSP2_9138102_M95160_EEPROM.bin"));
    static byte[] Eep() => File.ReadAllBytes(Path.Combine(Ref.Root, "firmware/DSP2_9138102_MC9S12DT256_0L01Y_EEPROM.bin"));

    [ResearchTheory]
    [InlineData(0x020, 0x42, 0)]
    [InlineData(0x052, 0x45, 0)]
    [InlineData(0x074, 0x47, 0)]
    [InlineData(0x3E6, 0x7E, 0)]
    [InlineData(0x576, 0x97, 0)]
    public void SpiAddressMapsToBlock(int addr, int block, int index) => Assert.Equal((block, index), Dynamics.SpiToBlock(addr));

    [ResearchFact]
    public void TablesMatchPhysicalDumps()
    {
        var cd = Bmw();
        var spi = Spi();
        Assert.Equal(2, Dynamics.SelectedSet(cd));
        Assert.Equal(spi.AsSpan(0x516, 90).ToArray(), Dynamics.ReadGal(cd, 2));
        Assert.Equal(spi.AsSpan(0x576, 200).ToArray(), Dynamics.ReadMap(cd, 2));
        Assert.Equal(spi.AsSpan(0x6A6, 200).ToArray(), Dynamics.ReadMap(cd, 3));
        var eep = Eep();
        Assert.Equal(eep.AsSpan(0x0BE, 90).ToArray(), Dynamics.ReadGal(cd, 0));
        Assert.Equal(eep.AsSpan(0x11B, 200).ToArray(), Dynamics.ReadMap(cd, 0));
        Assert.Equal([20, 50, 90, 125, 150, 165, 190, 220, 240, 250], Dynamics.GalRow(Dynamics.ReadGal(cd, 2)!, 1));
    }

    [ResearchTheory]
    [InlineData(110, 0.0)]
    [InlineData(115, 3.52)]
    [InlineData(128, 8.94)]
    [InlineData(210, 20.0)]
    public void DecodeGae(int v, double db) => Assert.InRange(Dynamics.DecodeDb((byte)v), db - 0.01, db + 0.01);

    [ResearchFact]
    public void EncodeGaeRoundTrips()
    {
        for (int v = 110; v <= 199; v++) Assert.Equal(v, Dynamics.EncodeDb(Dynamics.DecodeDb((byte)v)));
        Assert.Equal(210, Dynamics.EncodeDb(20));
        Assert.Equal(110, Dynamics.EncodeDb(-3));
    }

    [ResearchFact]
    public void WriteMapTouchesOnlyItsBlocks()
    {
        var cd = Bmw();
        var before = cd.Clone();
        var flat = Enumerable.Repeat((byte)110, 200).ToArray();
        Dynamics.WriteMap(cd, 2, flat);
        Assert.Equal(flat, Dynamics.ReadMap(cd, 2));
        Assert.Equal(Dynamics.ReadMap(before, 3), Dynamics.ReadMap(cd, 3));
        Assert.Equal(Dynamics.ReadGal(before, 2), Dynamics.ReadGal(cd, 2));
        var changed = cd.Numbers.Where(n => !cd[n].SequenceEqual(before[n])).ToList();
        Assert.All(changed, n => Assert.InRange(n, 0x97, 0xA3));
        Dynamics.WriteMap(cd, 0, flat);                                   // internal fallback
        Assert.Equal(flat, Dynamics.ReadMap(cd, 0));
        Assert.Equal(Dynamics.ReadGal(before, 0), Dynamics.ReadGal(cd, 0));
    }

    [ResearchFact]
    public void CompressorValues()
    {
        var cd = Bmw();
        var c = Dynamics.ReadCompressor(cd)!;
        Assert.Equal(new Dynamics.Compressor(10, 10, 0x0F, 0, 0x7FDADE), c);
        Assert.InRange(Dynamics.CoeffToMs(c.Release), 19.5, 20.5);
        Assert.False(c.Off);
        Dynamics.WriteCompressor(cd, c with { Threshold0 = 255 });
        Assert.True(Dynamics.ReadCompressor(cd)!.Off);
        Assert.InRange(Dynamics.MsToCoeff(Dynamics.CoeffToMs(0x7FDADE)), 0x7FDADD, 0x7FDADF);
    }

    [ResearchFact]
    public void LimiterValuesAndDbRoundTrip()
    {
        var cd = Bmw();
        var crc = Bank.CheckCrc(cd);
        var l = Dynamics.ReadLimiter(cd)!;
        Assert.Equal(new Dynamics.Limiter(0x7FB5C8, 0, 0x081385, 0x7ECA9D, 4), l);
        Assert.InRange(l.LimitDb, -30.1, -29.9);
        Assert.InRange(l.MakeupDb, 23.9, 24.1);
        Assert.InRange(l.CeilingDb, -6.2, -5.9);
        var n = Dynamics.LimiterFromDb(l, -24, 18, 0, Dynamics.CoeffToMs(l.Release));
        Dynamics.WriteLimiter(cd, n);
        var r = Dynamics.ReadLimiter(cd)!;
        Assert.InRange(r.LimitDb, -24.01, -23.99);
        Assert.InRange(r.MakeupDb, 17.99, 18.01);
        Assert.Equal(l.Release, r.Release);
        Assert.NotEqual(crc, Bank.CheckCrc(cd));                          // stored CRC now stale; Studio fixes it
    }

    [ResearchFact]
    public void ToneCurves()
    {
        var cd = Bmw();
        var t = Dynamics.ReadTone(cd)!;
        Assert.Equal(315, t.BassHz);
        Assert.Equal(3150, t.TrebleHz);
        Assert.Equal([99, 94, 39, 4, 0, 0, 0], t.Bass);
        Assert.Equal([0, 0, 0, 4, 39, 95, 99], t.Treble);
        Dynamics.WriteTone(cd, t with { Bass = [99, 99, 50, 10, 0, 0, 0] });
        Assert.Equal([99, 99, 50, 10, 0, 0, 0], Dynamics.ReadTone(cd)!.Bass);
        Assert.Equal(t.Treble, Dynamics.ReadTone(cd)!.Treble);
    }
}
