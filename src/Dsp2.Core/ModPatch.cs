using System.Reflection;
using System.Text.Json.Nodes;

namespace Dsp2.Core;

/// <summary>One operation of a firmware patch: copy bytes from the base image, or write own bytes.</summary>
public sealed record PatchOp(int At, int? CopyFrom, int Length, byte[]? Data);

/// <summary>Firmware patch (format dsp2-patch/1). It contains only the code written for the mod and
/// copy references into the user's own base image, never firmware of the manufacturer. Applying it
/// to the exact base (SHA-256) gives the exact mod image (SHA-256 checked again).</summary>
public sealed record ModPatch(string Id, string Name, string Version, IReadOnlyList<string> Features,
                              string BaseName, string BaseSha256, string ResultSha256, string ResultCrc,
                              IReadOnlyList<PatchOp> Ops)
{
    public const string Format = "dsp2-patch/1";

    public int LiteralBytes => Ops.Where(o => o.Data != null).Sum(o => o.Data!.Length);
    public int CopiedBytes => Ops.Where(o => o.CopyFrom != null).Sum(o => o.Length);

    public string Summary => $"{Name} for {BaseName} (result CRC {ResultCrc}; features: {string.Join(", ", Features)})";

    public static ModPatch Parse(string json)
    {
        var o = JsonNode.Parse(json)!.AsObject();
        if (o["format"]?.ToString() != Format) throw new InvalidDataException($"Not a {Format} patch.");
        var ops = new List<PatchOp>();
        foreach (var n in o["ops"]!.AsArray())
        {
            var op = n!.AsObject();
            int at = (int)op["at"]!;
            if (op["copy"] is { } c) ops.Add(new PatchOp(at, (int)c, (int)op["len"]!, null));
            else
            {
                var d = Convert.FromHexString(op["data"]!.ToString());
                ops.Add(new PatchOp(at, null, d.Length, d));
            }
        }
        return new ModPatch(o["id"]!.ToString(), o["name"]!.ToString(), o["version"]!.ToString(),
            o["features"]?.AsArray().Select(x => x!.ToString()).ToList() ?? [],
            o["base_name"]!.ToString(), o["base_sha256"]!.ToString(), o["result_sha256"]!.ToString(),
            o["result_crc"]!.ToString(), ops);
    }

    static List<ModPatch>? _builtIn;

    /// <summary>Patches shipped inside the program (Resources/Mods/*.json).</summary>
    public static IReadOnlyList<ModPatch> BuiltIn
    {
        get
        {
            if (_builtIn != null) return _builtIn;
            var asm = Assembly.GetExecutingAssembly();
            var list = new List<ModPatch>();
            foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith("Dsp2.Core.Mods.")).Order(StringComparer.Ordinal))
            {
                using var s = asm.GetManifestResourceStream(name)!;
                using var r = new StreamReader(s);
                list.Add(Parse(r.ReadToEnd()));
            }
            return _builtIn = list;
        }
    }

    /// <summary>Patches that fit this exact base image.</summary>
    public static List<ModPatch> ForBase(byte[] image)
    {
        var sha = FlashImage.Sha256(image);
        return BuiltIn.Where(p => p.BaseSha256 == sha).ToList();
    }

    /// <summary>SHA-256 of all images the program knows: supported originals and the patch results.</summary>
    public static IReadOnlySet<string> KnownSha256 => BuiltIn.SelectMany(p => new[] { p.BaseSha256, p.ResultSha256 })
        .Append(Flasher.OriginalSha).ToHashSet();

    /// <summary>Applies the patch; throws if the base or the result is not exactly as expected.</summary>
    public byte[] Apply(byte[] image)
    {
        if (image.Length != FlashImage.FileSize)
            throw new ArgumentException($"Base image has {image.Length} bytes, expected 2 MiB in BDM layout.");
        var sha = FlashImage.Sha256(image);
        if (sha == ResultSha256) throw new ArgumentException($"The image already is {Name}.");
        if (sha != BaseSha256)
            throw new ArgumentException($"Base image SHA-256 {sha[..16]}... does not match {BaseName} ({BaseSha256[..16]}...). " +
                                        "Use an unmodified flash read of a supported amplifier.");
        var o = (byte[])image.Clone();
        foreach (var op in Ops)
        {
            if (op.At < 0 || op.At + op.Length > o.Length) throw new InvalidDataException($"Patch {Id}: operation outside the image.");
            if (op.CopyFrom is int src) Array.Copy(image, src, o, op.At, op.Length);
            else op.Data!.CopyTo(o, op.At);
        }
        var got = FlashImage.Sha256(o);
        if (got != ResultSha256) throw new InvalidDataException($"Patch {Id}: result SHA-256 {got[..16]}... differs from {ResultSha256[..16]}...");
        if (FlashImage.Crc(o) != FlashImage.StoredCrc(o)) throw new InvalidDataException($"Patch {Id}: flash CRC of the result does not match.");
        return o;
    }
}
