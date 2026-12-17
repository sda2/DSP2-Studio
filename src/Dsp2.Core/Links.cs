using System.Diagnostics;
using System.IO.Ports;
using System.Text.RegularExpressions;

namespace Dsp2.Core;

/// <summary>A request/answer channel to the DSP. Requests and answers are DS2 frames (6A ...).</summary>
public interface ILink : IDisposable
{
    /// <summary>Sends a DS2 request, returns the DS2 answer (status A0). Throws
    /// <see cref="Ds2TimeoutException"/>, <see cref="Ds2ChecksumException"/> or
    /// <see cref="NegativeResponseException"/>.</summary>
    byte[] Transact(byte[] frame, TimeSpan? timeout = null);

    /// <summary>Port name for logs, empty for simulated links.</summary>
    string Port => "";

    /// <summary>Identity of the physical connection (type, port, line settings).</summary>
    string Key => GetType().Name + ":" + Port;
}

public enum Transport { InCar, Bench }

public sealed record LineSettings(string Port, int Baud = 9600, Parity Parity = Parity.Even,
                                  double TimeoutSeconds = 0.8, double GapSeconds = 0.06)
{
    public static Parity ParseParity(string p) => p.ToUpperInvariant() switch
    {
        "E" => Parity.Even, "N" => Parity.None, "O" => Parity.Odd,
        _ => throw new ArgumentException("Parity E, N or O expected.")
    };

    public string ParityLetter => Parity switch { Parity.None => "N", Parity.Odd => "O", _ => "E" };
}

/// <summary>DS2 over K-Line (in-car diagnostic adapter). The adapter may echo the request.</summary>
public class SerialLink : ILink
{
    protected readonly SerialPort Ser;
    protected readonly LineSettings Settings;
    readonly List<byte> _buf = new();
    bool? _echo;   // null = not yet known

    public SerialLink(LineSettings s)
    {
        Settings = s;
        Ser = new SerialPort(s.Port, s.Baud, s.Parity, 8, StopBits.One)
        {
            ReadTimeout = (int)(s.TimeoutSeconds * 1000),
            WriteTimeout = 2000,
        };
        Ser.Open();
    }

    public string Port => Settings.Port;
    public string Key => $"{GetType().Name}:{Settings.Port}:{Settings.Baud}:{Settings.ParityLetter}";

    protected int ReadSome(byte[] into, int count, int timeoutMs)
    {
        Ser.ReadTimeout = Math.Max(1, timeoutMs);
        try { return Ser.Read(into, 0, count); }
        catch (TimeoutException) { return 0; }
    }

    bool Fill(int n, int timeoutMs)
    {
        var tmp = new byte[256];
        while (_buf.Count < n)
        {
            int got = ReadSome(tmp, Math.Min(tmp.Length, n - _buf.Count), timeoutMs);
            if (got == 0) break;
            _buf.AddRange(tmp.AsSpan(0, got).ToArray());
        }
        return _buf.Count >= n;
    }

    public virtual byte[] Transact(byte[] frame, TimeSpan? timeout = null)
    {
        int tmo = (int)(timeout?.TotalMilliseconds ?? Settings.TimeoutSeconds * 1000);
        _buf.Clear();
        Ser.DiscardInBuffer();
        Ser.Write(frame, 0, frame.Length);
        Ser.BaseStream.Flush();
        if (_echo != false)
        {
            if (Fill(frame.Length, tmo) && _buf.Take(frame.Length).SequenceEqual(frame))
            {
                _buf.RemoveRange(0, frame.Length);
                _echo ??= true;
            }
            else _echo ??= false;
        }
        if (!Fill(2, tmo)) throw new Ds2TimeoutException($"no answer to command {frame[2]:X2} within {tmo} ms");
        int len = _buf[1];
        if (len < 4 || len > 0x40 || !Fill(len, tmo))
            throw new Ds2TimeoutException($"answer incomplete (len=0x{len:x2})");
        var resp = _buf.Take(len).ToArray();
        _buf.RemoveRange(0, len);
        Thread.Sleep(TimeSpan.FromSeconds(Settings.GapSeconds));
        if (Ds2.Xor(resp.AsSpan(0, len - 1)) != resp[^1])
            throw new Ds2ChecksumException("answer XOR wrong: " + Hex.Of(resp));
        if (resp[2] != Ds2.RespOk)
        {
            // through the cluster gateway the loader answers 6A len B1 <code> XOR (like 6A len 3F B1 <code> on the K-Bus)
            byte code = resp[2] == 0xB1 && len >= 5 ? resp[3] : resp[2];
            throw new NegativeResponseException(code, resp);
        }
        return resp;
    }

    public void Dispose()
    {
        if (Ser.IsOpen) Ser.Close();
        Ser.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>Direct K-Bus frames on the serial INPA adapter at the amplifier (OBD.INI MODE=KBUS).
/// Request 3F LEN 6A CMD DATA XOR, answer 6A LEN 3F STATUS DATA XOR; echo and other modules are skipped.</summary>
public sealed class KBusLink(LineSettings s) : SerialLink(s)
{
    const byte Tester = 0x3F;

    public override byte[] Transact(byte[] frame, TimeSpan? timeout = null)
    {
        if (frame.Length < 4 || frame[0] != Ds2.DspAddr || frame[1] != frame.Length || Ds2.Xor(frame) != 0)
            throw new ArgumentException("Invalid DS2 request for the DSP.");
        var tmo = timeout ?? TimeSpan.FromSeconds(Settings.TimeoutSeconds);
        var body = new List<byte> { Tester, (byte)(frame.Length - 1), Ds2.DspAddr };
        body.AddRange(frame[2..^1]);
        body.Add(Ds2.Xor(body.ToArray()));
        Ser.DiscardInBuffer();
        Ser.Write(body.ToArray(), 0, body.Count);
        Ser.BaseStream.Flush();
        var sw = Stopwatch.StartNew();
        var buf = new List<byte>();
        var tmp = new byte[256];
        while (sw.Elapsed < tmo)
        {
            // like pyserial: a read blocks up to the full timeout for the first byte
            int got = ReadSome(tmp, tmp.Length, (int)Math.Max(1, (tmo - sw.Elapsed).TotalMilliseconds));
            if (got == 0) break;
            buf.AddRange(tmp.AsSpan(0, got).ToArray());
            while (buf.Count >= 2)
            {
                int size = buf[1] + 2;
                if (size < 4) { buf.RemoveAt(0); continue; }
                if (buf.Count < size) break;
                var packet = buf.Take(size).ToArray();
                if (Ds2.Xor(packet) != 0)
                {
                    if (packet[0] == Ds2.DspAddr && packet[2] == Tester)
                        throw new Ds2ChecksumException("K-Bus answer XOR wrong.");
                    buf.RemoveAt(0);
                    continue;
                }
                buf.RemoveRange(0, size);
                if (packet[0] != Ds2.DspAddr || packet[2] != Tester)
                    continue;    // echo, broadcast or another module
                if (size < 5 || packet[3] != Ds2.RespOk)
                {
                    // loader answers 6A len 3F B1 <code> XOR, the application 6A len 3F <status> ...
                    byte status = size >= 5 ? packet[3] : (byte)0;
                    byte code = status == 0xB1 && size >= 6 ? packet[4] : status;
                    throw new NegativeResponseException(code, packet,
                        "Negative K-Bus answer: " + Hex.Of(packet));
                }
                Thread.Sleep(TimeSpan.FromSeconds(Settings.GapSeconds));
                return Ds2.Build(Ds2.RespOk, packet.AsSpan(4, size - 5));
            }
        }
        throw new Ds2TimeoutException("No complete K-Bus answer from the DSP (6A → 3F).");
    }
}

/// <summary>Answers ident and block reads from a captured DS2 trace.</summary>
public sealed class ReplayLink : ILink
{
    readonly Dictionary<string, byte[]> _map = new();

    public ReplayLink(string path)
    {
        byte[] raw = File.ReadAllBytes(path);
        if (!path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
        {
            var text = Regex.Replace(System.Text.Encoding.Latin1.GetString(raw), @"^\s*\w+\s*:", "");
            raw = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                      .Select(t => Convert.ToByte(t, 16)).ToArray();
        }
        var fr = Ds2.SplitFrames(raw);
        for (int i = 0; i + 1 < fr.Count; i++)
            if ((fr[i][2] == Ds2.CmdIdent || fr[i][2] == Ds2.CmdReadBlock) && fr[i + 1][2] == Ds2.RespOk)
                _map[Hex.Of(fr[i])] = fr[i + 1];
    }

    public byte[] Transact(byte[] frame, TimeSpan? timeout = null)
        => _map.TryGetValue(Hex.Of(frame), out var r) ? r : throw new Ds2TimeoutException("not in the trace");

    public void Dispose() { }
}

/// <summary>Dry run: records the frame sequence without sending. Answers block reads with the
/// last written block, so a write with read-back runs through.</summary>
public sealed class DryLink(byte[]? marker = null, byte[]? flash = null) : ILink
{
    public List<byte[]> Sent { get; } = new();
    readonly byte[] _marker = marker ?? [0xFF, 0x16, 0x31];
    byte[] _pending = [];

    public byte[] Transact(byte[] frame, TimeSpan? timeout = null)
    {
        Sent.Add(frame);
        switch (frame[2])
        {
            case Ds2.CmdIdent:
                return Ds2.Build(Ds2.RespOk, Hex.Parse("891257510402061321060902"));
            case Ds2.CmdReadMarker:
                return Ds2.Build(Ds2.RespOk, _marker);
            case Ds2.CmdWriteBlock:
                _pending = frame[4..^1];
                return Ds2.Build(Ds2.RespOk);
            case Ds2.CmdReadBlock:
                return Ds2.Build(Ds2.RespOk, _pending);
            case Ds2.CmdReadMem when flash != null:
                int page = frame[4], addr = (frame[5] << 8) | frame[6], n = frame[7];
                int off = FlashImage.Offset(page, addr);
                return Ds2.Build(Ds2.RespOk, flash.AsSpan(off, n));
            default:
                return Ds2.Build(Ds2.RespOk);
        }
    }

    public void Dispose() { }
}
