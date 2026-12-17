using System.Collections;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Dsp2.Core;

namespace Dsp2.Tests;

static class Init
{
    [ModuleInitializer]
    internal static void Culture()
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    }
}

/// <summary>Reference data from dotnet/tools/export_reference.py and a mismatch collector.</summary>
public sealed class Ref
{
    /// <summary>Private research tree with device backups and firmware images (env DSP2_RESEARCH, else a parent
    /// folder holding dsp_flasher). Not part of the public repository; tests that need it are skipped without it.</summary>
    public static readonly string? Research = FindResearch();
    public static string Root => Research ?? throw new DirectoryNotFoundException("Research data not available (DSP2_RESEARCH).");
    public static readonly string Repo = FindRepo();
    public static readonly string Dir = Path.Combine(Repo, "tests", "reference");

    static string? FindResearch()
    {
        var env = Environment.GetEnvironmentVariable("DSP2_RESEARCH");
        if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(Path.Combine(env, "dsp_flasher"))) return env;
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "dsp_flasher"))) d = d.Parent;
        return d?.FullName;
    }

    static string FindRepo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "DSP2-Studio.slnx"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("Repository root (DSP2-Studio.slnx) not found.");
    }

    public static JsonObject Load(string name) => JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, name)))!.AsObject();

    public static IEnumerable<object[]> Datasets()
        => JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, "index.json")))!.AsArray().Select(n => new object[] { n!.ToString() });

    public readonly List<string> Errors = new();
    public void Fail(string path, string msg) { if (Errors.Count < 400) Errors.Add($"{path}: {msg}"); }

    public void AssertNone(string what)
    {
        if (Errors.Count > 0)
            Assert.Fail($"{what}: {Errors.Count} mismatch(es)\n" + string.Join("\n", Errors.Take(60)));
    }

    static double? AsDouble(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.GetValueKind() == System.Text.Json.JsonValueKind.String)
            return v.GetValue<string>() switch { "inf" => double.PositiveInfinity, "-inf" => double.NegativeInfinity, "nan" => double.NaN, _ => null };
        if (v.GetValueKind() != System.Text.Json.JsonValueKind.Number) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        return double.Parse(v.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static bool Near(double a, double b, double rel = 1e-9, double abs = 1e-12)
    {
        if (double.IsNaN(a) || double.IsNaN(b)) return double.IsNaN(a) && double.IsNaN(b);
        if (double.IsInfinity(a) || double.IsInfinity(b)) return a == b;
        return Math.Abs(a - b) <= Math.Max(abs, rel * Math.Max(Math.Abs(a), Math.Abs(b)));
    }

    /// <summary>Compares a C# value with the reference JSON (numbers with tolerance, lists element-wise).</summary>
    public void Eq(string path, JsonNode? exp, object? act, double rel = 1e-9, double abs = 1e-12)
    {
        switch (act)
        {
            case null:
                if (exp != null) Fail(path, $"expected {exp.ToJsonString()}, got null");
                return;
            case string s:
                if (exp is not JsonValue ev || ev.GetValueKind() != System.Text.Json.JsonValueKind.String || ev.GetValue<string>() != s)
                    Fail(path, $"expected {exp?.ToJsonString() ?? "null"}, got \"{s}\"");
                return;
            case bool b:
                if (exp is not JsonValue bv || bv.GetValueKind() is not (System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False) || bv.GetValue<bool>() != b)
                    Fail(path, $"expected {exp?.ToJsonString() ?? "null"}, got {b}");
                return;
            case int or long or byte or ushort or short or uint:
                long l = Convert.ToInt64(act);
                var dl = AsDouble(exp);
                if (dl == null || dl.Value != l) Fail(path, $"expected {exp?.ToJsonString() ?? "null"}, got {l}");
                return;
            case double d:
                var dd = AsDouble(exp);
                if (dd == null || !Near(dd.Value, d, rel, abs)) Fail(path, $"expected {exp?.ToJsonString() ?? "null"}, got {d:R}");
                return;
            case JsonNode jn:
                if (!JsonNode.DeepEquals(exp, jn)) Fail(path, $"expected {exp?.ToJsonString() ?? "null"}, got {jn.ToJsonString()}");
                return;
            case ITuple t:
                EqList(path, exp, Enumerable.Range(0, t.Length).Select(i => t[i]).ToList(), rel, abs);
                return;
            case IEnumerable e:
                EqList(path, exp, e.Cast<object?>().ToList(), rel, abs);
                return;
        }
        Fail(path, $"unsupported type {act.GetType().Name}");
    }

    void EqList(string path, JsonNode? exp, List<object?> items, double rel, double abs)
    {
        if (exp is not JsonArray a) { Fail(path, $"expected {exp?.ToJsonString() ?? "null"}, got list[{items.Count}]"); return; }
        if (a.Count != items.Count) { Fail(path, $"length {a.Count} expected, got {items.Count}: {a.ToJsonString()} vs [{string.Join(", ", items)}]"); return; }
        for (int i = 0; i < items.Count; i++) Eq($"{path}[{i}]", a[i], items[i], rel, abs);
    }

    public static string? S(JsonNode? n) => n?.ToString();
    public static int I(JsonNode? n) => n!.GetValue<int>();
}

/// <summary>Fact that needs the private research data; skipped in a public checkout.</summary>
public sealed class ResearchFactAttribute : FactAttribute
{
    public ResearchFactAttribute() { if (Ref.Research == null) Skip = "needs the private research data (set DSP2_RESEARCH)"; }
}

/// <summary>Theory that needs the private research data; skipped in a public checkout.</summary>
public sealed class ResearchTheoryAttribute : TheoryAttribute
{
    public ResearchTheoryAttribute() { if (Ref.Research == null) Skip = "needs the private research data (set DSP2_RESEARCH)"; }
}
