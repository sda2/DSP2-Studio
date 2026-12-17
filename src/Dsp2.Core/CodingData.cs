using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Dsp2.Core;

/// <summary>Coding blocks of one device (block number → bytes) plus the ident info.
/// Blocks 00..3F have 31 bytes (internal EEPROM), 40..BE 16 bytes (M95160).
/// Every change goes through <see cref="Set"/>, which bumps <see cref="Version"/>
/// (derived views such as the filter bank stream are cached per version).</summary>
public sealed class CodingData
{
    readonly SortedDictionary<int, byte[]> _blocks = new();

    public JsonObject? Info { get; set; }
    public int Version { get; private set; }

    internal int CacheVersion = -1;
    internal byte[]? CachedStream;
    internal IReadOnlyList<OutputPath>? CachedGraph;

    public CodingData() { }

    public CodingData(IDictionary<int, byte[]> blocks, JsonObject? info = null)
    {
        foreach (var (n, d) in blocks) _blocks[n] = (byte[])d.Clone();
        Info = info;
    }

    public IEnumerable<int> Numbers => _blocks.Keys;
    public int Count => _blocks.Count;
    public bool Contains(int n) => _blocks.ContainsKey(n);

    /// <summary>The stored bytes (do not modify the returned array; use <see cref="Set"/>).</summary>
    public byte[]? Get(int n) => _blocks.TryGetValue(n, out var d) ? d : null;
    public byte[] this[int n] => _blocks[n];

    public void Set(int n, ReadOnlySpan<byte> data)
    {
        _blocks[n] = data.ToArray();
        Version++;
    }

    public void Remove(int n)
    {
        if (_blocks.Remove(n)) Version++;
    }

    public CodingData Clone()
    {
        var c = new CodingData(_blocks, Info?.DeepClone() as JsonObject);
        return c;
    }

    public IEnumerable<KeyValuePair<int, byte[]>> Blocks => _blocks;

    public int DataBytes => _blocks.Values.Sum(b => b.Length);

    public bool SameBlock(CodingData other, int n)
    {
        var a = Get(n);
        var b = other.Get(n);
        return a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);
    }

    /// <summary>Copy with only the given blocks.</summary>
    public CodingData Subset(IEnumerable<int> numbers)
    {
        var keep = numbers.ToHashSet();
        return new CodingData(_blocks.Where(kv => keep.Contains(kv.Key)).ToDictionary(), Info?.DeepClone() as JsonObject);
    }
}

/// <summary>Reading and writing coding backups (.json, .epb, .bin), compatible with dsp_tool.py.</summary>
public static class CodingFiles
{
    public static readonly string[] Formats = ["json", "epb", "bin"];
    public const string DefaultBlocks = "0x00-0x1A,0x40-0xBE";
    public const int PageStride = 0x100;

    static CodingFiles() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static Encoding Cp1252 => Encoding.GetEncoding(1252,
        EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);

    public static CodingData Load(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".json")
        {
            var j = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            var cd = new CodingData { Info = j["info"] as JsonObject };
            if (cd.Info != null) j.Remove("info");
            foreach (var (k, v) in j["blocks"]!.AsObject())
                cd.Set(Convert.ToInt32(k, 16), Hex.Parse(v!.GetValue<string>()));
            return cd;
        }
        if (ext is ".epb" or ".txt")
        {
            var cd = new CodingData();
            var lines = File.ReadAllText(path, Cp1252).Split('\n');
            var rx = new Regex(@"^([0-9A-Fa-f]{2}) : (.*?)\s*$");
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd('\r');
                var m = rx.Match(line);
                if (m.Success)
                    cd.Set(Convert.ToInt32(m.Groups[1].Value, 16),
                           m.Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                            .Select(x => Convert.ToByte(x, 16)).ToArray());
                else if (i == 0)
                    cd.Info = new JsonObject { ["header"] = line.Trim() };
            }
            return cd;
        }
        throw new ArgumentException(".bin alone is not enough: the block sizes (16 or 31 bytes) are lost. Use .json or .epb.");
    }

    /// <summary>Writes the chosen formats (default all three). Returns the paths.</summary>
    public static List<string> Save(string basePath, CodingData cd, IEnumerable<string>? formats = null)
    {
        var fm = (formats ?? Formats).ToList();
        var unknown = fm.Except(Formats).OrderBy(x => x).ToList();
        if (unknown.Count > 0)
            throw new ArgumentException($"Unknown format(s): {string.Join(", ", unknown)}");
        var written = new List<string>();
        if (fm.Contains("json"))
        {
            var blocks = new JsonObject();
            foreach (var (n, d) in cd.Blocks) blocks[n.ToString("X2")] = Hex.Of(d);
            var root = new JsonObject { ["info"] = cd.Info?.DeepClone(), ["blocks"] = blocks };
            TextFile.Write(basePath + ".json", PyJson.Dumps(root, indent: 1, ensureAscii: true));
            written.Add(basePath + ".json");
        }
        if (fm.Contains("epb")) written.Add(SaveEpb(basePath, cd));
        if (fm.Contains("bin")) written.Add(SaveBin(basePath, cd));
        return written;
    }

    public static string EpbHeader(JsonObject? info)
    {
        string hdr = "DSP Coding data";
        string? S(string k) => info?[k]?.ToString();
        if (!string.IsNullOrEmpty(S("sachnummer")))
            hdr += $" ( TOP_DSP2 {S("sachnummer")} hw:{S("hw")} sw:{S("sw")} ci:{S("ci")} di:{S("di")} bi:{S("bi")} )";
        else if (!string.IsNullOrEmpty(S("header")))
            hdr = S("header")!;
        return hdr;
    }

    static string SaveEpb(string basePath, CodingData cd)
    {
        var sb = new StringBuilder();
        sb.Append(EpbHeader(cd.Info)).Append("\r\n");
        foreach (var (n, d) in cd.Blocks)
            sb.Append($"{n:X2} : ").Append(string.Join(' ', d.Select(b => b.ToString("X2")))).Append(" \r\n");
        File.WriteAllText(basePath + ".epb", sb.ToString(), Cp1252);
        return basePath + ".epb";
    }

    public static byte[] BinImage(CodingData cd)
    {
        int top = (cd.Numbers.Max() + 1) * PageStride;
        var img = new byte[top];
        Array.Fill(img, (byte)0xFF);
        foreach (var (n, d) in cd.Blocks) d.CopyTo(img, n * PageStride);
        return img;
    }

    static string SaveBin(string basePath, CodingData cd)
    {
        File.WriteAllBytes(basePath + ".bin", BinImage(cd));
        return basePath + ".bin";
    }

    /// <summary>File name from the ident: DSP2_&lt;part&gt;_HW.._SW.._DI.._CI.._&lt;kind&gt;.
    /// If a file of that name exists, the date is appended, if needed also the time.</summary>
    public static string SuggestName(JsonObject? info, string kind = "Backup", string folder = ".",
                                     IEnumerable<string>? exts = null, DateTime? now = null)
    {
        var e = (exts ?? [".json", ".epb", ".bin"]).ToList();
        string? S(string k) => info?[k]?.ToString();
        string b = !string.IsNullOrEmpty(S("sachnummer"))
            ? $"DSP2_{S("sachnummer")!.Replace(".", "")}_HW{S("hw")}_SW{S("sw")}_DI{S("di")}_CI{S("ci")}_{kind}"
            : $"DSP2_unbekannt_{kind}";
        var t = now ?? DateTime.Now;
        foreach (var cand in new[] { b, $"{b}_{t:yyyy-MM-dd}", $"{b}_{t:yyyy-MM-dd_HHmmss}" })
            if (!e.Any(x => File.Exists(Path.Combine(folder, cand + x))))
                return cand;
        return $"{b}_{t:yyyy-MM-dd_HHmmss}";
    }
}

/// <summary>Text files as Python writes them in text mode on Windows ('\n' becomes CRLF),
/// so files of both versions stay byte-identical.</summary>
public static class TextFile
{
    public static string Crlf(string text) => text.Replace("\r\n", "\n").Replace("\n", "\r\n");

    public static void Write(string path, string text, Encoding? enc = null)
        => File.WriteAllText(path, Crlf(text), enc ?? new UTF8Encoding(false));

    public static void Append(string path, string text, Encoding? enc = null)
        => File.AppendAllText(path, Crlf(text), enc ?? new UTF8Encoding(false));
}

/// <summary>JSON text exactly like Python's json.dumps (indent, ensure_ascii, key order kept),
/// so files written by both versions are byte-identical.</summary>
public static class PyJson
{
    public static string Dumps(JsonNode? node, int? indent = 1, bool ensureAscii = true)
    {
        var sb = new StringBuilder();
        Write(sb, node, indent, ensureAscii, 0);
        return sb.ToString();
    }

    static void Write(StringBuilder sb, JsonNode? node, int? indent, bool ascii, int level)
    {
        string Nl(int l) => indent is int i ? "\n" + new string(' ', i * l) : "";
        string sep = indent is null ? ", " : ",";
        switch (node)
        {
            case null:
                sb.Append("null");
                break;
            case JsonObject o:
                if (o.Count == 0) { sb.Append("{}"); break; }
                sb.Append('{');
                bool first = true;
                foreach (var (k, v) in o)
                {
                    if (!first) sb.Append(sep);
                    first = false;
                    sb.Append(Nl(level + 1));
                    Str(sb, k, ascii);
                    sb.Append(": ");
                    Write(sb, v, indent, ascii, level + 1);
                }
                sb.Append(Nl(level)).Append('}');
                break;
            case JsonArray a:
                if (a.Count == 0) { sb.Append("[]"); break; }
                sb.Append('[');
                for (int i = 0; i < a.Count; i++)
                {
                    if (i > 0) sb.Append(sep);
                    sb.Append(Nl(level + 1));
                    Write(sb, a[i], indent, ascii, level + 1);
                }
                sb.Append(Nl(level)).Append(']');
                break;
            case JsonValue v:
                var el = v.GetValueKind();
                if (el == System.Text.Json.JsonValueKind.String) Str(sb, v.GetValue<string>(), ascii);
                else if (el == System.Text.Json.JsonValueKind.True) sb.Append("true");
                else if (el == System.Text.Json.JsonValueKind.False) sb.Append("false");
                else if (v.TryGetValue<long>(out var l)) sb.Append(l.ToString(CultureInfo.InvariantCulture));
                else if (v.TryGetValue<int>(out var n)) sb.Append(n.ToString(CultureInfo.InvariantCulture));
                else sb.Append(PyFloat(v.GetValue<double>()));
                break;
        }
    }

    /// <summary>Python repr of a float (shortest round-trip, '1e-05' style exponents).</summary>
    public static string PyFloat(double d)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsPositiveInfinity(d)) return "Infinity";
        if (double.IsNegativeInfinity(d)) return "-Infinity";
        var r = d.ToString("R", CultureInfo.InvariantCulture);
        if (r.Contains('E'))
        {
            var parts = r.Split('E');
            int exp = int.Parse(parts[1], CultureInfo.InvariantCulture);
            if (exp >= -4 && exp < 16)
                return d.ToString("0.0###################", CultureInfo.InvariantCulture);
            return parts[0] + "e" + (exp < 0 ? "-" : "+") + Math.Abs(exp).ToString("00");
        }
        return r.Contains('.') ? r : r + ".0";
    }

    /// <summary>Python format spec 'g' (6 significant digits, trailing zeros removed).</summary>
    public static string PyG(double d, int precision = 6)
    {
        if (double.IsNaN(d)) return "nan";
        if (double.IsInfinity(d)) return d > 0 ? "inf" : "-inf";
        if (d == 0) return double.IsNegative(d) ? "-0" : "0";
        int exp = (int)Math.Floor(Math.Log10(Math.Abs(d)));
        // rounding may carry into the next power of ten
        var rounded = double.Parse(d.ToString("E" + (precision - 1), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        exp = (int)Math.Floor(Math.Log10(Math.Abs(rounded)));
        if (exp < -4 || exp >= precision)
        {
            var m = (rounded / Math.Pow(10, exp)).ToString("0." + new string('#', precision - 1), CultureInfo.InvariantCulture);
            return m + "e" + (exp < 0 ? "-" : "+") + Math.Abs(exp).ToString("00");
        }
        int decimals = Math.Max(0, precision - 1 - exp);
        return rounded.ToString("0." + new string('#', decimals), CultureInfo.InvariantCulture);
    }

    static void Str(StringBuilder sb, string s, bool ascii)
    {
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (c < 0x20 || (ascii && c > 0x7E)) sb.Append($"\\u{(int)c:x4}");
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }
}
