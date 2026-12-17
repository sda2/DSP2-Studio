namespace Dsp2.Core;

/// <summary>CRC-16/ARC (poly 0x8005 reflected = 0xA001, init 0, no final XOR).
/// Used for the filter bank, the flash, the loader kernels, the EEPROM areas and the mod info block.</summary>
public static class Crc16Arc
{
    static readonly ushort[] Table = BuildTable();

    static ushort[] BuildTable()
    {
        var t = new ushort[256];
        for (int i = 0; i < 256; i++)
        {
            int c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (c >> 1) ^ 0xA001 : c >> 1;
            t[i] = (ushort)c;
        }
        return t;
    }

    public static ushort Compute(ReadOnlySpan<byte> data, ushort crc = 0)
    {
        foreach (byte b in data)
            crc = (ushort)((crc >> 8) ^ Table[(crc ^ b) & 0xFF]);
        return crc;
    }
}

/// <summary>DS2 frames: [ADR] [LEN] [CMD] [DATA ...] [XOR], LEN = total length.</summary>
public static class Ds2
{
    public const byte DspAddr = 0x6A;
    public const byte CmdIdent = 0x00;
    public const byte CmdFaults = 0x04;
    public const byte CmdReadMem = 0x06;
    public const byte CmdReadBlock = 0x08;
    public const byte CmdWriteBlock = 0x09;
    public const byte CmdReadMarker = 0x0E;
    public const byte CmdWriteMarker = 0x0F;
    public const byte CmdInfo = 0x1B;
    public const byte CmdControl = 0x1C;   // reset (1C 00), live commands (1C 11/13/14/20/21/22/26)
    public const byte RespOk = 0xA0;
    public const int MemMax = 0x21;
    /// <summary>K-Bus frame limit: longer frames overwrite MCU RAM $1AF (firmware without rx_guard).</summary>
    public const int KBusFrameMax = 36;

    public static byte Xor(ReadOnlySpan<byte> data)
    {
        byte v = 0;
        foreach (byte b in data) v ^= b;
        return v;
    }

    public static byte[] Build(byte cmd, ReadOnlySpan<byte> data = default, byte addr = DspAddr)
    {
        var f = new byte[data.Length + 4];
        f[0] = addr;
        f[1] = (byte)(data.Length + 4);
        f[2] = cmd;
        data.CopyTo(f.AsSpan(3));
        f[^1] = Xor(f.AsSpan(0, f.Length - 1));
        return f;
    }

    public static byte[] Build(byte cmd, params byte[] data) => Build(cmd, data.AsSpan());

    /// <summary>Data bytes of an answer frame (between status byte and XOR).</summary>
    public static byte[] Payload(byte[] resp) => resp[3..^1];

    public static List<byte[]> SplitFrames(ReadOnlySpan<byte> raw)
    {
        var o = new List<byte[]>();
        int i = 0;
        while (i + 1 < raw.Length)
        {
            int n = raw[i + 1];
            if (n < 4 || i + n > raw.Length) break;
            o.Add(raw.Slice(i, n).ToArray());
            i += n;
        }
        return o;
    }

    /// <summary>Checks the K-Bus length limit (3F prepended). Throws if too long.</summary>
    public static byte[] CheckFrameLength(byte[] frame, string text = "")
    {
        if (frame.Length + 1 > KBusFrameMax)
            throw new ArgumentException($"{(text == "" ? "Telegram" : text)}: {frame.Length + 1} bytes on the K-Bus, " +
                $"limit {KBusFrameMax} (longer frames overwrite MCU RAM $1AF). Nothing sent.");
        return frame;
    }

    /// <summary>"0x00-0x1A,0x40-0xBE" → block numbers.</summary>
    public static List<int> ParseRanges(string spec)
    {
        var o = new List<int>();
        foreach (var raw in spec.Split(','))
        {
            var part = raw.Trim();
            if (part.Length == 0) continue;
            var dash = part.IndexOf('-');
            if (dash > 0)
            {
                int a = ParseInt(part[..dash]), b = ParseInt(part[(dash + 1)..]);
                for (int k = a; k <= b; k++) o.Add(k);
            }
            else o.Add(ParseInt(part));
        }
        return o;
    }

    static int ParseInt(string s)
    {
        s = s.Trim();
        return s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? Convert.ToInt32(s[2..], 16) : int.Parse(s);
    }
}

public static class Hex
{
    /// <summary>Lower-case hex with separator, like Python bytes.hex(' ').</summary>
    public static string Of(ReadOnlySpan<byte> data, string sep = " ")
        => string.Join(sep, data.ToArray().Select(b => b.ToString("x2")));

    public static string Upper(ReadOnlySpan<byte> data) => Of(data).ToUpperInvariant();

    public static byte[] Parse(string text)
    {
        var s = new string(text.Where(c => !char.IsWhiteSpace(c) && c != ',').ToArray());
        return Convert.FromHexString(s);
    }
}

/// <summary>The device answered with a status other than A0.</summary>
public class NegativeResponseException(byte code, byte[] frame, string? message = null)
    : Exception(message ?? $"negative answer 0x{code:X2}: {Hex.Of(frame)}")
{
    public byte Code { get; } = code;
    public byte[] Frame { get; } = frame;
}

/// <summary>No or incomplete answer.</summary>
public class Ds2TimeoutException(string message) : TimeoutException(message);

/// <summary>Answer with a wrong XOR byte.</summary>
public class Ds2ChecksumException(string message) : Exception(message);
