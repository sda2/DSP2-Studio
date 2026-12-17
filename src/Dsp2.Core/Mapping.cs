using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Dsp2.Core;

public sealed record OutputLabel(int Output, string Role, (double Lo, double Hi)? Band, string Source, int Pair,
                                 string Pin, string Speaker);

/// <summary>Display texts: internal identifiers (German, as in the Python version and the
/// mapping file) to English.</summary>
public static class Names
{
    static readonly Dictionary<string, string> Map = new()
    {
        ["Hochpass"] = "High-pass", ["HP-artig"] = "HP-like", ["Tiefpass"] = "Low-pass",
        ["Peak/EQ"] = "Peak/EQ", ["Bandpass"] = "Band-pass", ["Identitaet"] = "Identity",
        ["Konstant"] = "Constant", ["leer"] = "empty", ["unbekannt"] = "unknown",
        ["Delayparameter"] = "Delay data", ["Durchlass"] = "Pass-through", ["Notch"] = "Notch",
        ["Allpass"] = "All-pass", ["Low-Shelf"] = "Low-shelf", ["High-Shelf"] = "High-shelf",
        ["Basszweig"] = "Bass branch", ["Schleife"] = "loop", ["stumm"] = "muted",
        ["Subwoofer"] = "Subwoofer", ["Bass"] = "Bass", ["Tiefton"] = "Woofer", ["Hochton"] = "Tweeter",
        ["Mittelton"] = "Midrange", ["Breitband"] = "Full-range", ["Mittel-/Hochton"] = "Mid/Tweeter",
        ["Tief-/Mittelton"] = "Woofer/Mid", ["vorn"] = "front", ["hinten"] = "rear",
        ["Vorne"] = "Front", ["Hinten"] = "Rear", ["Links"] = "Left", ["Rechts"] = "Right",
    };

    static string Title(string w) => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant();

    /// <summary>English display text for a filter type, role, zone or speaker name.</summary>
    public static string Display(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        if (Map.TryGetValue(text, out var v)) return v;
        if (text.StartsWith("Summenpfad")) return "Sum path" + text["Summenpfad".Length..];
        var words = text.Split(' ');
        if (words.Length > 1 && words.All(w => Map.ContainsKey(w) || Map.ContainsKey(Title(w))))
            return string.Join(' ', words.Select(w => Map.TryGetValue(w, out var x) ? x : Map[Title(w)]));
        return text;
    }
}

/// <summary>Output → pin → speaker table (zuordnung.json) and vehicle detection.</summary>
public static class Mapping
{
    public static readonly string[] Vehicles = ["E83", "E85", "E86"];
    static readonly Dictionary<string, string> RoleClass = new()
    {
        ["Hochton"] = "Hochton", ["Mittelton"] = "Mittelton", ["Tief-/Mittelton"] = "Mittelton",
        ["Mittel-/Hochton"] = "Mittelton", ["Tiefton"] = "Tiefton", ["Subwoofer"] = "Sub",
        ["Bass"] = "Sub", ["Breitband"] = "Mittelton",
    };

    public static JsonObject DefaultMapping()
    {
        JsonObject Outs() { var o = new JsonObject(); for (int k = 0; k < Bank.NOut; k++) o[k.ToString()] = ""; return o; }
        var pins = new JsonObject();
        var veh = new JsonObject();
        foreach (var v in Vehicles) { pins[v] = new JsonObject(); veh[v] = Outs(); }
        return new JsonObject
        {
            ["hinweis"] = "pins: DSP output -> amplifier pin (hardware, measure once). " +
                          "pinbelegung: per vehicle pin -> speaker from the BMW wiring diagram " +
                          "(e.g. newTIS A18 amplifier). fahrzeuge: direct names per output, take precedence.",
            ["pins"] = Outs(),
            ["pinbelegung"] = pins,
            ["fahrzeuge"] = veh,
        };
    }

    public static JsonObject Load(string path)
    {
        var m = DefaultMapping();
        if (!File.Exists(path)) return m;
        var data = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8))!.AsObject();
        if (data["pins"] is JsonObject p)
            foreach (var (k, v) in p) m["pins"]![k] = v?.ToString() ?? "";
        if (data["fahrzeuge"] is JsonObject f)
            foreach (var (veh, names) in f)
            {
                if (m["fahrzeuge"]![veh] is not JsonObject target)
                {
                    target = new JsonObject();
                    for (int k = 0; k < Bank.NOut; k++) target[k.ToString()] = "";
                    m["fahrzeuge"]![veh] = target;
                }
                foreach (var (k, v) in names!.AsObject()) target[k] = v?.ToString() ?? "";
            }
        if (data["pinbelegung"] is JsonObject pb)
            foreach (var (veh, pinsOf) in pb)
            {
                if (m["pinbelegung"]![veh] is not JsonObject target) m["pinbelegung"]![veh] = target = new JsonObject();
                foreach (var (pin, v) in pinsOf!.AsObject()) target[pin.Trim()] = v?.ToString() ?? "";
            }
        foreach (var (key, val) in data)
            if (!m.ContainsKey(key) && val is JsonValue jv && jv.GetValueKind() == System.Text.Json.JsonValueKind.String)
                m[key] = jv.GetValue<string>();
        return m;
    }

    public static string Save(JsonObject m, string path)
    {
        TextFile.Write(path, PyJson.Dumps(m, 1, ensureAscii: false));
        return path;
    }

    static JsonObject Table(JsonObject m, string key, string? vehicle)
        => (m[key] as JsonObject)?[vehicle ?? ""] as JsonObject ?? new JsonObject();

    /// <summary>Speaker channels from the pin-out: [(pins 'a/b', name)], sorted.</summary>
    public static List<(string Pins, string Name)> SpeakerChannels(JsonObject m, string? vehicle)
    {
        var groups = new Dictionary<string, List<string>>();
        var order = new List<string>();
        foreach (var (p, name) in Table(m, "pinbelegung", vehicle))
        {
            string n = name?.ToString() ?? "";
            if (!groups.TryGetValue(n, out var l)) { groups[n] = l = []; order.Add(n); }
            l.Add(p);
        }
        return order.Select(n => (string.Join('/', groups[n].OrderBy(x => int.Parse(x))), n))
                    .OrderBy(x => x.Item1, StringComparer.Ordinal).ThenBy(x => x.n, StringComparer.Ordinal)
                    .Select(x => (x.Item1, x.n)).ToList();
    }

    /// <summary>Speaker for a pin per the pin-out; several pins with '/' or ','.</summary>
    public static string PinSpeaker(JsonObject m, string? vehicle, string? pin)
    {
        var table = Table(m, "pinbelegung", vehicle);
        var names = new List<string>();
        foreach (var p in Regex.Split(pin ?? "", "[/,+ ]+"))
            if (p.Length > 0 && table[p]?.ToString() is { Length: > 0 } n && !names.Contains(n))
                names.Add(n);
        return string.Join(" / ", names);
    }

    public static (string Typ, string Zone, string Side) SpeakerClass(string name)
    {
        var n = name.ToLowerInvariant();
        string typ = n.Contains("hochton") ? "Hochton" : n.Contains("mittelton") ? "Mittelton"
                   : n.Contains("tiefton") ? "Tiefton" : n.Contains("subwoofer") ? "Sub" : "";
        string zone = n.Contains("vorn") ? "vorn" : n.Contains("hinten") ? "hinten" : "";
        string side = n.Contains("links") ? "links" : n.Contains("rechts") ? "rechts" : "";
        return (typ, zone, side);
    }

    /// <summary>Assigns outputs to the speaker channels of a vehicle: role from the chain, zone and
    /// side from the channel flags (side A assumed = sideA). Returns (unique hits, result, unassigned).</summary>
    public static (int Hits, SortedDictionary<int, (string Pins, string Name)> Result, List<(string Pins, string Name)> Free)
        VehicleFit(CodingData cd, JsonObject m, string vehicle, string sideA = "links")
    {
        var free = SpeakerChannels(m, vehicle);
        var flags = Bank.ChannelFlags(cd).ToDictionary(f => f.Output);
        string sideB = sideA == "links" ? "rechts" : "links";
        var result = new SortedDictionary<int, (string, string)>();
        foreach (var r in Bank.OutputRoles(cd))
        {
            if (!RoleClass.TryGetValue(r.Role, out var cls)) continue;
            flags.TryGetValue(r.Output, out var f);
            string side = f?.Side == "A" ? sideA : f?.Side == "B" ? sideB : "";
            var hits = new List<(string, string)>();
            foreach (var (pins, name) in free)
            {
                var (typ, zone, sd) = SpeakerClass(name);
                if (typ != cls || (side != "" && sd != "" && sd != side)) continue;
                if (cls != "Sub" && f is { Zone.Length: > 0 } && zone != "" && zone != f.Zone) continue;
                hits.Add((pins, name));
            }
            if (hits.Count == 1)
            {
                result[r.Output] = hits[0];
                free.Remove(hits[0]);
            }
        }
        return (result.Count, result, free);
    }

    public static string? BestVehicle(CodingData cd, JsonObject m)
    {
        var pb = m["pinbelegung"] as JsonObject;
        var scores = (pb?.Select(kv => kv.Key) ?? []).OrderBy(v => v, StringComparer.Ordinal)
            .Where(v => SpeakerChannels(m, v).Count > 0)
            .Select(v => (VehicleFit(cd, m, v).Hits, v)).ToList();
        if (scores.Count == 0) return null;
        var best = scores.OrderByDescending(s => s.Hits).ThenByDescending(s => s.v, StringComparer.Ordinal).First();
        return best.Hits > 0 ? best.v : null;
    }

    /// <summary>Vehicle from block 45:04 (E85/E83 bit), E86 via the C02 bank.</summary>
    public static string? VehicleFromCoding(CodingData cd)
    {
        var b = cd.Get(Timing.ConstBlock);
        var label = Bank.DetectVariant(cd);
        if (b != null && b.Length > 4 && b[4] != 0xFF)
        {
            if ((b[4] & 0x02) != 0) return "E83";
            if ((b[4] & 0x01) != 0) return label == "E86" ? "E86" : "E85";
        }
        return label;
    }

    /// <summary>Per output: role (coding), pin (hardware), speaker (vehicle).</summary>
    public static List<OutputLabel> OutputLabels(CodingData cd, JsonObject m, string? vehicle = null, double fs = Biquad.FsDefault)
    {
        var names = Table(m, "fahrzeuge", vehicle);
        return Bank.OutputRoles(cd, fs).Select(r =>
        {
            string pin = m["pins"]?[r.Output.ToString()]?.ToString() ?? "";
            string sp = names[r.Output.ToString()]?.ToString() ?? "";
            if (sp == "") sp = PinSpeaker(m, vehicle, pin);
            return new OutputLabel(r.Output, r.Role, r.Band, r.Source, r.Pair, pin, sp);
        }).ToList();
    }

    /// <summary>Role and speaker name from the coding alone: role + zone (flag) + side (A = left);
    /// confirmed in the E86 for all 10 outputs (DSP report section 25).</summary>
    public static List<OutputLabel> CodingLabels(CodingData cd, double fs = Biquad.FsDefault)
    {
        var flags = Bank.ChannelFlags(cd).ToDictionary(f => f.Output);
        return Bank.OutputRoles(cd, fs).Select(r =>
        {
            flags.TryGetValue(r.Output, out var f);
            string name = "";
            if (r.Role != "stumm")
            {
                var parts = new List<string> { r.Role };
                if (f is { Zone.Length: > 0 }) parts.Add(f.Zone == "vorn" ? "Vorne" : "Hinten");
                if (f is { Side.Length: > 0 }) parts.Add(f.Side == "A" ? "Links" : "Rechts");
                name = string.Join(' ', parts);
            }
            return new OutputLabel(r.Output, r.Role, r.Band, r.Source, r.Pair, "", name);
        }).ToList();
    }

    /// <summary>Names for the Studio: like <see cref="CodingLabels"/>, but a muted output keeps the role of the band it
    /// plays when unmuted, and an output fed by the summed bass path is a subwoofer whatever its filters
    /// (a 30-80 Hz sub would otherwise read as "Tiefton"). CodingLabels stays as is (parity with the Python tool).</summary>
    public static List<OutputLabel> StudioLabels(CodingData cd, double fs = Biquad.FsDefault)
    {
        var flags = Bank.ChannelFlags(cd).ToDictionary(f => f.Output);
        var graph = Bank.SignalGraph(cd);
        return CodingLabels(cd, fs).Select(x =>
        {
            var p = graph[x.Output];
            if (p.Source.IsNull) return x;
            var (lo, hi, peak) = Bank.OutputBand(cd, x.Output, fs, skipMuted: true);
            string role = p.Source.IsSum ? "Subwoofer" : peak < -100 ? "stumm" : Bank.ClassifyBand(lo, hi);
            flags.TryGetValue(x.Output, out var f);
            string name = "";
            if (role != "stumm")
            {
                var parts = new List<string> { role };
                if (f is { Zone.Length: > 0 }) parts.Add(f.Zone == "vorn" ? "Vorne" : "Hinten");
                if (f is { Side.Length: > 0 }) parts.Add(f.Side == "A" ? "Links" : "Rechts");
                name = string.Join(' ', parts);
            }
            return x with { Role = role, Band = (lo, hi), Speaker = name };
        }).ToList();
    }

    /// <summary>Creates test files and a protocol to fill in. Returns the file list.</summary>
    public static List<string> WriteTestSet(CodingData cd, string outdir, string mode = "solo", JsonObject? m = null,
                                            string? vehicle = null, double fs = Biquad.FsDefault)
    {
        Directory.CreateDirectory(outdir);
        m ??= DefaultMapping();
        var labels = OutputLabels(cd, m, vehicle, fs).ToDictionary(x => x.Output);
        var written = new List<string>();
        var lines = new List<string>
        {
            $"Channel test {mode}  -  base bank: {Bank.DetectVariant(cd) ?? "unbekannt"}, vehicle {vehicle ?? "-"}",
            "Write each file (reset 1C 00 reloads), then note which speakers/pins play.",
            "Finally write the original file back.\n",
        };
        var channels = SpeakerChannels(m, vehicle);
        if (channels.Count > 0)
        {
            lines.Add($"Speaker channels at connector X10266 ({vehicle}), checklist:");
            int i = 1;
            foreach (var (pins, name) in channels.OrderBy(c => int.Parse(c.Pins.Split('/')[0])))
                lines.Add($"  [{i++}] Pins {pins,-6} {name}");
            lines.Add("");
        }
        foreach (var t in Bank.TestPlan(cd, mode))
        {
            var bank = Bank.MakeTestBank(cd, t.Active);
            bank.Info = null;
            written.AddRange(CodingFiles.Save(Path.Combine(outdir, t.Name), bank));
            string roles = string.Join(", ", t.Active.Select(k => $"{k}={labels[k].Role}"));
            lines.Add($"{t.Name,-14} {t.Why,-28} active: {roles}");
            lines.Add($"{"",14} observed:   ____________________________________________\n");
        }
        if (mode == "binaer")
        {
            lines.Add("Evaluation: a speaker playing in pass bit_b means bit b is set.");
            lines.Add("The code gives the output:");
            foreach (var (k, c) in Bank.BinaryCodes(cd))
                lines.Add($"  Code {Convert.ToString(c, 2).PadLeft(4, '0')} ({c,2})  ->  output {k,2}  ({Names.Display(labels[k].Role)})");
        }
        var proto = Path.Combine(outdir, $"protokoll_{mode}.txt");
        TextFile.Write(proto, string.Join('\n', lines) + "\n");
        written.Add(proto);
        return written;
    }
}
