using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dsp2.Core;

/// <summary>Settings from appsettings.json next to the executable (CLI and Studio share the file).
/// Missing file or keys fall back to the defaults below. Relative paths are resolved against Root.</summary>
public sealed class AppSettings
{
    public const string FileName = "appsettings.json";

    // connection
    public string? Port { get; set; }
    public Transport Transport { get; set; } = Transport.InCar;
    public int Baud { get; set; } = 9600;
    public string Parity { get; set; } = "E";
    public double TimeoutSeconds { get; set; } = 0.8;
    public double GapSeconds { get; set; } = 0.06;

    // paths (relative to Root)
    public string Root { get; set; } = "";
    public string Backups { get; set; } = "backups";
    public string LiveLog { get; set; } = "backups/live_record_log.txt";
    public string Mapping { get; set; } = "zuordnung.json";
    public string OriginalImage { get; set; } = "";       // empty = choose the image in the dialog
    public string FlashLogs { get; set; } = "backups/flash";
    public string Kernels { get; set; } = "";          // empty = kernels embedded in the program

    // files
    public List<string> SaveFormats { get; set; } = ["json", "epb", "bin"];
    public double Fs { get; set; } = Biquad.FsDefault;

    /// <summary>Path of the settings file that was read (null = defaults only).</summary>
    public string? SourceFile { get; private set; }

    /// <summary>Default data folder of an installed program: Documents\DSP2-Studio.</summary>
    public static string UserDataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DSP2-Studio");

    /// <summary>Resolved root folder: setting, else Documents\DSP2-Studio (created on demand).</summary>
    public string RootDir
    {
        get
        {
            var baseDir = SourceFile != null ? Path.GetDirectoryName(SourceFile)! : AppContext.BaseDirectory;
            if (!string.IsNullOrWhiteSpace(Root)) return Path.GetFullPath(Root, baseDir);
            Directory.CreateDirectory(UserDataDir);
            return UserDataDir;
        }
    }

    public string Resolve(string path) => string.IsNullOrWhiteSpace(path) ? "" : Path.GetFullPath(path, RootDir);
    public string BackupDir => Resolve(Backups);
    public string LiveLogPath => Resolve(LiveLog);
    public string MappingPath => Resolve(Mapping);
    public string OriginalImagePath => Resolve(OriginalImage);
    public string FlashLogDir => Resolve(FlashLogs);
    public string? KernelDir => string.IsNullOrWhiteSpace(Kernels) ? null : Resolve(Kernels);

    public LineSettings Line(string? port = null, int? baud = null, string? parity = null, double? gap = null)
    {
        var p = port ?? Port ?? throw new ArgumentException("No port given (--port or Connection.Port in appsettings.json).");
        return new LineSettings(p, baud ?? Baud, LineSettings.ParseParity(parity ?? Parity), TimeoutSeconds, gap ?? GapSeconds);
    }

    public ILink OpenLink(LineSettings s, Transport? transport = null)
        => (transport ?? Transport) == Transport.Bench ? new KBusLink(s) : new SerialLink(s);

    /// <summary>Reads the settings file; path null = appsettings.json next to the executable.</summary>
    public static AppSettings Load(string? path = null)
    {
        var s = new AppSettings();
        path ??= Path.Combine(AppContext.BaseDirectory, FileName);
        if (!File.Exists(path)) return s;
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(path),
                                  documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException e) { throw new InvalidDataException($"{path}: {e.Message}"); }
        s.SourceFile = Path.GetFullPath(path);
        if (root?["Connection"] is JsonObject c)
        {
            s.Port = Str(c, "Port") ?? s.Port;
            if (Str(c, "Transport") is { } t)
                s.Transport = t.ToLowerInvariant() switch
                {
                    "bench" or "kbus" or "k-bus" => Transport.Bench,
                    "incar" or "car" or "kline" or "k-line" => Transport.InCar,
                    _ => throw new InvalidDataException($"{path}: Connection.Transport must be InCar or Bench."),
                };
            s.Baud = (int)(Num(c, "Baud") ?? s.Baud);
            s.Parity = Str(c, "Parity") ?? s.Parity;
            s.TimeoutSeconds = Num(c, "TimeoutSeconds") ?? s.TimeoutSeconds;
            s.GapSeconds = Num(c, "GapSeconds") ?? s.GapSeconds;
        }
        if (root?["Paths"] is JsonObject p)
        {
            s.Root = Str(p, "Root") ?? s.Root;
            s.Backups = Str(p, "Backups") ?? s.Backups;
            s.LiveLog = Str(p, "LiveLog") ?? s.LiveLog;
            s.Mapping = Str(p, "Mapping") ?? s.Mapping;
            s.OriginalImage = Str(p, "OriginalImage") ?? s.OriginalImage;
            s.FlashLogs = Str(p, "FlashLogs") ?? s.FlashLogs;
            s.Kernels = Str(p, "Kernels") ?? s.Kernels;
        }
        if (root?["Files"] is JsonObject f)
        {
            if (f["SaveFormats"] is JsonArray a)
            {
                var list = a.Select(x => x?.ToString().ToLowerInvariant() ?? "").ToList();
                if (list.Count == 0 || list.Any(x => !CodingFiles.Formats.Contains(x)))
                    throw new InvalidDataException($"{path}: Files.SaveFormats allows json, epb, bin.");
                s.SaveFormats = list;
            }
            s.Fs = Num(f, "Fs") ?? s.Fs;
        }
        return s;
    }

    static string? Str(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue<string>(out var x) ? x : null;

    static double? Num(JsonObject o, string k) => o[k] switch
    {
        JsonValue v when v.TryGetValue<double>(out var d) => d,
        JsonValue v when v.TryGetValue<string>(out var t) && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };

    /// <summary>Default file content, written next to the published executables.</summary>
    public const string DefaultJson = """
        {
          // DSP2 tool settings. Relative paths are resolved against Paths.Root;
          // an empty Root means: Documents\DSP2-Studio.
          "Connection": {
            "Port": "COM3",
            "Transport": "InCar",      // InCar = K-Line in the vehicle (echo), Bench = INPA adapter on the amplifier K-Bus
            "Baud": 9600,
            "Parity": "E",
            "TimeoutSeconds": 0.8,
            "GapSeconds": 0.06
          },
          "Paths": {
            "Root": "",
            "Backups": "backups",
            "LiveLog": "backups/live_record_log.txt",
            "Mapping": "zuordnung.json",
            "OriginalImage": "",
            "FlashLogs": "backups/flash",
            "Kernels": ""              // empty = flash kernels embedded in the program (checked by manifest)
          },
          "Files": {
            "SaveFormats": [ "json", "epb", "bin" ],
            "Fs": 44100
          }
        }
        """;
}
