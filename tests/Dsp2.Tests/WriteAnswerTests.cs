using Dsp2.Core;
using Xunit;

namespace Dsp2.Tests;

/// <summary>Block write without an answer: the read-back decides (Studio "no answer", 04.12.2026).</summary>
public class WriteAnswerTests
{
    /// <summary>Stores writes like the device; drops the answer to 09 and optionally the write itself.</summary>
    sealed class SilentWriteLink(bool store, bool readAnswers = true) : ILink
    {
        public readonly Dictionary<int, byte[]> Mem = new() { [0x45] = new byte[16], [0x06] = new byte[31] };
        public TimeSpan? WriteTimeout;

        public byte[] Transact(byte[] frame, TimeSpan? timeout = null)
        {
            switch (frame[2])
            {
                case Ds2.CmdWriteBlock:
                    WriteTimeout = timeout;
                    if (store) Mem[frame[3]] = frame[4..^1];
                    throw new Ds2TimeoutException("no answer to command 09");
                case Ds2.CmdReadBlock when readAnswers:
                    return Ds2.Build(Ds2.RespOk, Mem[frame[3]]);
                default:
                    throw new Ds2TimeoutException("no answer");
            }
        }

        public void Dispose() { }
    }

    static CodingData One(int n, byte fill)
    {
        var cd = new CodingData();
        cd.Set(n, Enumerable.Repeat(fill, n < 0x40 ? 31 : 16).ToArray());
        return cd;
    }

    [Theory]
    [InlineData(0x45)]
    [InlineData(0x06)]
    public void StoredWithoutAnswerPasses(int n)
    {
        var link = new SilentWriteLink(store: true);
        var log = new List<string>();
        Device.WriteAll(link, One(n, 0x11), true, log.Add);
        Assert.Equal(Device.WriteTimeout, link.WriteTimeout);
        Assert.Contains(log, l => l.Contains("stored without an answer"));
    }

    [Fact]
    public void NotStoredFailsWithBlockAndFrame()
    {
        var e = Assert.Throws<InvalidOperationException>(() => Device.WriteAll(new SilentWriteLink(store: false), One(0x06, 0x11)));
        Assert.Contains("Block 06", e.Message);
        Assert.Contains("36-byte frame", e.Message);
        Assert.Contains("not stored", e.Message);
    }

    [Fact]
    public void DeadDeviceNamesTheBlock()
    {
        var e = Assert.Throws<Ds2TimeoutException>(() => Device.WriteAll(new SilentWriteLink(true, readAnswers: false), One(0x45, 0x11)));
        Assert.Contains("Block 45", e.Message);
        Assert.Contains("21-byte frame", e.Message);
    }
}

public class RxGuardFrameTests
{
    [Fact]
    public void InternalBlocksRefusedOnRxGuardFirmware()
    {
        var cd = new CodingData();
        cd.Set(0x12, new byte[31]);
        cd.Set(0x47, new byte[16]);
        var e = Assert.Throws<InvalidOperationException>(() => Transfer.CheckFrames(new HashSet<string> { "delay2", "rx_guard" }, cd));
        Assert.Contains("12", e.Message);
        Assert.DoesNotContain("47", e.Message);
        Transfer.CheckFrames(new HashSet<string> { "delay2" }, cd);               // mod 0.1 / original: allowed
        var spiOnly = new CodingData();
        spiOnly.Set(0x47, new byte[16]);
        Transfer.CheckFrames(new HashSet<string> { "rx_guard" }, spiOnly);        // 21/22-byte frames pass the guard
    }
}

public class Write37Tests
{
    [ResearchFact]
    public void Mod03AllowsInternalBlocks()
    {
        var cd = new CodingData();
        cd.Set(0x12, new byte[31]);
        Transfer.CheckFrames(new HashSet<string> { "delay2", "rx_guard", "write37" }, cd);
        var img = File.ReadAllBytes(Path.Combine(Ref.Root, "analysis/results/delay_mod_0.3_ci02_2026-12-04/bench_delay_EXPERIMENTAL.bin"));
        var info = Firmware.ParseModInfo(img.AsSpan(Firmware.ModInfoOffset, Firmware.ModInfoLen).ToArray());
        Assert.NotNull(info);
        Assert.Contains("write37", info!.Features);
        Assert.Contains("rx_guard", info.Features);
    }
}
