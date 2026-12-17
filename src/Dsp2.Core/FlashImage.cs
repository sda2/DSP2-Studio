using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Dsp2.Core;

public enum FlashVerify { None, Double, Crc }

/// <summary>MC9S12DT256 flash image in the BDM dump layout: 2 MB, page PP at (PP-$30)*$10000 + CPU
/// address $8000-$BFFF, rest FF. Read via command 06 (bench: byte-identical with the BDM dump).</summary>
public static class FlashImage
{
    public const int FileSize = 0x200000;
    public const int CrcOffset = 0xF9FFC;            // 3F:9FFC CRC, 9FFE valid mark
    public static readonly int[] Pages = [0x38, 0x39, 0x3A, 0x3B, 0x3C, 0x3D, 0x3E, 0x3F];

    /// <summary>File offset for page and CPU address; page 0 means the fixed windows
    /// $4000-$7FFF = 3E, $C000-$FFFF = 3F.</summary>
    public static int Offset(int page, int addr)
    {
        if (page == 0 || addr < 0x8000 || addr >= 0xC000)
        {
            if (addr >= 0x4000 && addr < 0x8000) return 0xE8000 + addr - 0x4000;
            if (addr >= 0xC000) return 0xF8000 + addr - 0xC000;
        }
        return ((page - 0x30) << 16) + addr;
    }

    /// <summary>Flash CRC as 3F:EAF9: CRC-16/ARC over 3E, 3F (to 9FFB), 38-3D.</summary>
    public static ushort Crc(ReadOnlySpan<byte> img)
    {
        ushort c = 0;
        foreach (int pg in new[] { 0x3E, 0x3F, 0x38, 0x39, 0x3A, 0x3B, 0x3C, 0x3D })
        {
            int b = ((pg - 0x30) << 16) + 0x8000;
            c = Crc16Arc.Compute(img.Slice(b, pg == 0x3F ? 0x1FFC : 0x4000), c);
        }
        return c;
    }

    public static ushort StoredCrc(ReadOnlySpan<byte> img) => (ushort)((img[CrcOffset] << 8) | img[CrcOffset + 1]);

    /// <summary>True if the file range lies completely under the flash CRC.</summary>
    public static bool CrcCovered(int off, int n) => !(0xF9FFC < off + n && off < 0xFC000);

    /// <summary>SW, DI, CI from an image (3E:4005-4007).</summary>
    public static (byte Sw, byte Di, byte Ci) Ident(ReadOnlySpan<byte> img)
    {
        int o = Offset(0, Device.IdentFlash);
        return (img[o], img[o + 1], img[o + 2]);
    }

    public static bool IsReadError(Exception e)
        => e is TimeoutException or Ds2ChecksumException or NegativeResponseException or InvalidDataException;

    /// <summary>Reads the flash pages into an image. A DS2 answer carries no address; the XOR protects
    /// against bit errors, not against an answer with foreign content (the car read of 23.10. had three).
    /// Crc (default): every block once, blocks outside the flash CRC twice; then the flash CRC checks
    /// the image, on mismatch up to <paramref name="passes"/> strict passes (two equal fresh reads per
    /// block). Double: every block until two reads agree. None: single read.
    /// expect: known target (flasher read-back): blocks that differ are read again strictly.</summary>
    public static byte[] Read(ILink link, IReadOnlyList<int>? pages = null, int chunk = 32, int retries = 2,
                              Action<string>? log = null, Action<int, int>? progress = null,
                              FlashVerify verify = FlashVerify.Crc, int maxReads = 6, byte[]? expect = null,
                              int passes = 3, CancellationToken ct = default)
    {
        pages ??= Pages;
        log ??= _ => { };
        if (verify == FlashVerify.Crc && !pages.SequenceEqual(Pages)) verify = FlashVerify.Double;
        var img = new byte[FileSize];
        Array.Fill(img, (byte)0xFF);
        var addrs = pages.SelectMany(pg => Enumerable.Range(0, 0x4000 / chunk).Select(i => (pg, a: 0x8000 + i * chunk))).ToList();
        int total = addrs.Count, done = 0, repeats = 0;

        byte[] One(int pg, int addr)
        {
            for (int attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try { return Device.ReadMem(link, addr, chunk, pg); }
                catch (Exception e) when (IsReadError(e) && attempt < retries) { }
            }
        }

        byte[] Strict(int pg, int addr, byte[]? first = null)
        {
            var seen = new List<byte[]> { first ?? One(pg, addr) };
            while (true)
            {
                var nxt = One(pg, addr);
                if (seen.Any(s => s.AsSpan().SequenceEqual(nxt))) return nxt;
                seen.Add(nxt);
                repeats++;
                log($"{pg:X2}:{addr:X4}: reads differ, reading again");
                if (seen.Count >= maxReads)
                    throw new InvalidDataException($"{pg:X2}:{addr:X4}: {maxReads} reads, no two equal");
            }
        }

        foreach (var (pg, addr) in addrs)
        {
            done++;
            if (progress != null && done % 16 == 0) progress(done, total);
            int off = Offset(pg, addr);
            var data = One(pg, addr);
            if (verify == FlashVerify.Double || (verify == FlashVerify.Crc && !CrcCovered(off, chunk)))
                data = Strict(pg, addr, data);
            data.CopyTo(img, off);
            if (addr == 0xC000 - chunk) log($"Page {pg:X2} read");
        }
        if (verify == FlashVerify.Double) log($"Read twice, {repeats} block(s) had to be repeated");

        if (verify == FlashVerify.Crc)
        {
            bool ok = Crc(img) == StoredCrc(img);
            if (ok) log("Single read, flash CRC OK");
            for (int n = 1; n <= passes && !ok; n++)
            {
                log($"Flash CRC differs: strict pass {n} (two equal fresh reads per block)");
                int fixedCount = 0;
                foreach (var (pg, addr) in addrs)
                {
                    int off = Offset(pg, addr);
                    if (!CrcCovered(off, chunk)) continue;      // read strictly already
                    var data = Strict(pg, addr);
                    if (!data.AsSpan().SequenceEqual(img.AsSpan(off, chunk)))
                    {
                        data.CopyTo(img, off);
                        fixedCount++;
                        log($"{pg:X2}:{addr:X4}: corrected in strict pass {n}");
                    }
                }
                ok = Crc(img) == StoredCrc(img);
                log($"Strict pass {n}: {fixedCount} block(s) corrected, flash CRC " + (ok ? "OK" : "still differs"));
            }
        }

        if (expect != null)
        {
            var odd = addrs.Where(x => !img.AsSpan(Offset(x.pg, x.a), chunk).SequenceEqual(expect.AsSpan(Offset(x.pg, x.a), chunk))).ToList();
            if (odd.Count > 0) log($"{odd.Count} block(s) differ from the target: reading them again strictly");
            foreach (var (pg, addr) in odd) Strict(pg, addr).CopyTo(img, Offset(pg, addr));
        }
        return img;
    }

    public static string Sha256(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>Saves the image (BDM layout) and next to it &lt;name&gt;.json with source, pages read,
    /// ident, CRC and SHA-256. Returns the path of the side file.</summary>
    public static string Save(string path, byte[] img, IReadOnlyList<int>? pages = null, JsonObject? info = null,
                              string source = "Diagnosebefehl 06")
    {
        pages ??= Pages;
        File.WriteAllBytes(path, img);
        var (sw, di, ci) = Ident(img);
        var meta = new JsonObject
        {
            ["format"] = "2 MB as BDM dump: file = (page-$30)*$10000 + CPU address, rest FF",
            ["quelle"] = source,
            ["zeit"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            ["seiten_gelesen"] = new JsonArray(pages.Select(p => (JsonNode)p.ToString("X2")).ToArray()),
            ["ident"] = info?.DeepClone(),
            ["flash_3E4005"] = new JsonObject { ["sw"] = sw.ToString("X2"), ["di"] = di.ToString("X2"), ["ci"] = ci.ToString("X2") },
            ["flash_crc"] = new JsonObject { ["gespeichert"] = StoredCrc(img).ToString("X4"), ["berechnet"] = Crc(img).ToString("X4") },
            ["sha256"] = Sha256(img),
        };
        var side = Path.ChangeExtension(path, ".json");
        TextFile.Write(side, PyJson.Dumps(meta, 1, ensureAscii: false));
        return side;
    }
}
