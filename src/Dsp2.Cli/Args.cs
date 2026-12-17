using System.Globalization;

namespace Dsp2.Cli;

/// <summary>Minimal option parser: --name value, --flag, repeatable options, aliases.
/// Spec per command: "name|alias=v" (value), "name=f" (flag), "name=m" (repeatable value).</summary>
public sealed class Args
{
    readonly Dictionary<string, List<string>> _values = new();
    readonly HashSet<string> _flags = new();

    public sealed class UsageException(string message) : Exception(message);

    public static Args Parse(string command, IReadOnlyList<string> argv, params string[] spec)
    {
        var kinds = new Dictionary<string, (string Name, char Kind)>();
        foreach (var s in spec)
        {
            var (names, kind) = (s[..s.IndexOf('=')], s[^1]);
            var all = names.Split('|');
            foreach (var n in all) kinds["--" + n] = (all[0], kind);
        }
        var a = new Args();
        for (int i = 0; i < argv.Count; i++)
        {
            string arg = argv[i], val = "";
            int eq = arg.IndexOf('=');
            bool inline = arg.StartsWith("--") && eq > 0;
            if (inline) (arg, val) = (arg[..eq], arg[(eq + 1)..]);
            if (arg is "-h" or "--help") throw new UsageException("");
            if (!kinds.TryGetValue(arg, out var k))
                throw new UsageException($"{command}: unknown argument '{argv[i]}'");
            if (k.Kind == 'f')
            {
                if (inline) throw new UsageException($"{command}: {arg} takes no value");
                a._flags.Add(k.Name);
                continue;
            }
            if (!inline)
            {
                if (i + 1 >= argv.Count) throw new UsageException($"{command}: {arg} needs a value");
                val = argv[++i];
            }
            if (!a._values.TryGetValue(k.Name, out var list)) a._values[k.Name] = list = new();
            if (k.Kind == 'v' && list.Count > 0) list.Clear();
            list.Add(val);
        }
        return a;
    }

    public bool Flag(string name) => _flags.Contains(name);
    public bool Has(string name) => _values.ContainsKey(name);
    public string? Str(string name) => _values.TryGetValue(name, out var l) ? l[^1] : null;
    public List<string> All(string name) => _values.TryGetValue(name, out var l) ? l : [];

    public string Need(string name, string command)
        => Str(name) ?? throw new UsageException($"{command}: the argument --{name} is required");

    public int? Int(string name) => Str(name) is { } s ? ParseInt(name, s) : null;
    public double? Double(string name) => Str(name) is { } s ? ParseDouble(name, s) : null;

    public static int ParseInt(string name, string s)
        => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? v : throw new UsageException($"--{name}: invalid int value: '{s}'");

    public static double ParseDouble(string name, string s)
        => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v : throw new UsageException($"--{name}: invalid float value: '{s}'");

    public static int ParseHex(string name, string s)
    {
        var t = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s[2..] : s;
        return int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)
            ? v : throw new UsageException($"--{name}: invalid hex value: '{s}'");
    }

    /// <summary>Exactly one of the options must be present.</summary>
    public void OneOf(string command, params string[] names)
    {
        int n = names.Count(x => Has(x) || Flag(x));
        if (n != 1)
            throw new UsageException($"{command}: " + (n == 0 ? "one of the arguments " : "only one of the arguments ")
                                     + string.Join(' ', names.Select(x => "--" + x)) + (n == 0 ? " is required" : " is allowed"));
    }
}

/// <summary>Python format specifiers used by the original tool, invariant culture.</summary>
public static class Py
{
    static readonly CultureInfo C = CultureInfo.InvariantCulture;

    /// <summary>f"{v:.Nf}" / f"{v:+.Nf}"; keeps the sign of negative zero like Python.</summary>
    public static string F(double v, int digits, bool plus = false)
    {
        if (double.IsNaN(v)) return plus ? "+nan" : "nan";
        if (double.IsInfinity(v)) return v > 0 ? (plus ? "+inf" : "inf") : "-inf";
        var s = Math.Abs(v).ToString("F" + digits, C);
        return (double.IsNegative(v) ? "-" : plus ? "+" : "") + s;
    }

    public static string G(double v) => Dsp2.Core.PyJson.PyG(v);
    public static string X(int v, int width = 2) => v.ToString("X" + width, C);
    /// <summary>f"{v:#0Nx}" (width includes the 0x prefix).</summary>
    public static string Hx(int v, int width) => "0x" + v.ToString("x" + (width - 2), C);
    public static string List(IEnumerable<int> v) => "[" + string.Join(", ", v) + "]";
    public static string Bool(bool b) => b ? "True" : "False";
}
