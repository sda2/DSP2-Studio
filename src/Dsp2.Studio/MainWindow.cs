using System.ComponentModel;
using System.IO;
using System.IO.Ports;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Dsp2.Core;
using Microsoft.Win32;
using static Dsp2.Studio.Ui;

namespace Dsp2.Studio;

/// <summary>TOP-DSP2 Studio main window (port of dsp_studio.py). Data and device functions live in
/// Dsp2.Core; this class draws and calls them. Long device jobs run on a worker task.</summary>
public sealed partial class MainWindow : Window
{
    readonly AppSettings S;
    CodingData Blocks = new(), Baseline = new();
    JsonObject? Info;
    FirmwareProfile? Profile;
    CodingData? LiveState;            // DSP RAM state after a live transfer (null = stored state)
    readonly DeviceBackup Backup;
    int? Selected;
    readonly double[] Freqs = Biquad.LogFreqs(220);
    bool Busy, Flashing;
    Dictionary<int, string> _outNames = new();
    string? _saveDir;

    // header and bar
    readonly TextBlock lblDev = Text("", Muted, FontS), lblBlocks = Text("No data loaded", Muted, FontS),
        lblCrc = Text("", Muted, FontS), lblLive = Text("", Warn, FontS);
    readonly ComboBox transport = Combo(["In-Car", "Bench"], 0, 90);
    readonly ComboBox port = Combo([], -1, 120, editable: true);
    readonly TextBox baud = Entry("9600", 60);
    readonly ComboBox parity = Combo(["E", "N", "O"], 0, 50);
    readonly ProgressBar prog = new() { Width = 180, Minimum = 0, Maximum = 1 };
    readonly List<UIElement> busyControls = new();
    readonly TabControl nb = new(), nbAdv = new() { Padding = new Thickness(4) };
    readonly Dictionary<string, TabItem> tabs = new();
    readonly TextBox logBox = new()
    {
        IsReadOnly = true, FontFamily = Mono, FontSize = 12, Background = PanelBg, BorderThickness = new Thickness(0),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        TextWrapping = TextWrapping.NoWrap, AcceptsReturn = true,
    };

    double Fs => S.Fs;
    bool HaveBank => Bank.Stream(Blocks) != null;
    bool HaveBaseBank => Bank.Stream(Baseline) != null;

    public MainWindow(bool bench)
    {
        S = LoadSettings();
        Live.LogPath = S.LiveLogPath;
        Backup = new DeviceBackup(Path.Combine(S.BackupDir, "studio"));
        Title = "DSP2-Studio";
        Background = Bg;
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/Dsp2Studio.ico"));
        Foreground = Fg;
        Width = 1340; Height = 860; MinWidth = 1000; MinHeight = 640;
        transport.SelectedIndex = bench || S.Transport == Transport.Bench ? 1 : 0;
        baud.Text = S.Baud.ToString();
        parity.SelectedItem = S.Parity.ToUpperInvariant();
        Build();
        Log("Ready. Without a device: 'Load file …'." + (S.SourceFile != null ? $" Settings: {S.SourceFile}" : ""));
        Closing += OnClosing;
        Loaded += (_, _) =>
        {
            RefreshViews();
            if (AutoRead && port.Items.Count == 1) ReadIfEmpty();
        };
    }

    /// <summary>Read the device at start when exactly one port exists (off when a file is opened from the command line).</summary>
    public bool AutoRead { get; set; } = true;

    static AppSettings LoadSettings()
    {
        try { return AppSettings.Load(); }
        catch (Exception e)
        {
            Dialogs.Error(null, "Settings", $"{AppSettings.FileName}: {e.Message}\n\nDefaults are used.");
            return new AppSettings();
        }
    }

    // ------------------------------------------------------------------ build --
    void Build()
    {
        var root = new DockPanel();
        var head = new DockPanel { Margin = new Thickness(16, 12, 16, 6) };
        var title = Text("DSP2-Studio", Fg, 20, bold: true);
        DockPanel.SetDock(lblDev, Dock.Right);
        head.Children.Add(lblDev);
        head.Children.Add(title);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        var bar = Row(
            Text("Connection").Tip("Where the adapter is connected."),
            transport.M(6, 0, 12).Tip("In-Car: diagnostic socket of the vehicle (DS2 over K-Line: 6A len cmd … XOR, 9600 8E1).\n" +
                                      "Bench: INPA adapter wired to the amplifier's K-Bus (3F len 6A … XOR). Required for writing firmware."),
            Text("Port"), port.M(6, 0, 4).Tip("Serial port of the adapter."),
            Btn("↻", RefreshPorts, tip: "Rescan serial ports."));
        var ident = Btn("Identify", DoIdentify, tip: "00 ident (part number, HW/SW/DI/CI) plus firmware detection: 06 reads of " +
                        "3F:DFFC (stored flash CRC) and 3A:8000 (mod info block). Builds the menu for the detected firmware. Read-only.");
        bar.Children.Add(ident.M(8));
        busyControls.Add(ident);
        busyControls.Add(transport);
        transport.SelectionChanged += (_, _) => ChangeTransport();
        port.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(ReadIfEmpty);
        foreach (var p in Ports()) port.Items.Add(p);
        if (S.Port != null && port.Items.Contains(S.Port)) port.SelectedItem = S.Port;
        else if (port.Items.Count == 1) port.SelectedIndex = 0;
        else if (S.Port != null) port.Text = S.Port;
        var barB = new Border { Child = bar, Margin = new Thickness(16, 4, 16, 4) };
        DockPanel.SetDock(barB, Dock.Top);
        root.Children.Add(barB);

        var acts = new DockPanel { Margin = new Thickness(16, 6, 16, 2) };
        var left = Row();
        var right = Row();
        Button A(string text, Action a, string? style, string tip, StackPanel p)
        {
            var b = Btn(text, a, style, tip);
            busyControls.Add(b);
            p.Children.Add(b);
            return b;
        }
        A("Read device", DoRead, "Accent", "Ident, firmware detection, then 08 block reads 00-1A and 40-BE. " +
          "The result is saved as device backup (Documents\\DSP2-Studio\\backups\\studio).", left);
        A("Load file …", DoLoad, null, "Load coding data (.json/.epb/.txt). Without an ident the menu follows " +
          "the data (delay markers → delay mod).", left);
        var save = A("Save file …", () => DoSave(["json"]), null, "Save the edited blocks as .json (DSP2_Part_HW_SW_DI_CI_Backup). " +
                     "Other formats: arrow on the right.", left);
        save.Margin = new Thickness(0);
        var menu = new ContextMenu();
        foreach (var (label, fmts) in new[] {
                     ("Save as .json …", new[] { "json" }), ("Save as .epb (INPA/NCS) …", ["epb"]),
                     ("Save as .bin (block image) …", ["bin"]), ("Save all three formats …", CodingFiles.Formats) })
        {
            var mi = new MenuItem { Header = label };
            mi.Click += (_, _) => DoSave(fmts);
            menu.Items.Add(mi);
        }
        var more = A("▾", () => { }, null, "Other formats: .epb (INPA/NCS text), .bin (raw block image), or all three.", left);
        more.Padding = new Thickness(7, 5, 7, 5);
        more.Margin = new Thickness(1, 0, 6, 0);
        more.Click += (_, _) => { menu.PlacementTarget = more; menu.Placement = PlacementMode.Bottom; menu.IsOpen = true; };
        A("Revert all", DoReset, null, "Discard all edits; back to the last loaded or stored state.", left);
        A("Send live …", DoLiveBank, null, "Edited state into DSP RAM: 1C 20/21/22/26/11/13, mod parameters via 1C 14. " +
          "EEPROM unchanged; lost at the next reload.", right);
        A("Live restore …", DoLiveRestore, null, "Resend the stored state to DSP RAM (all bank parts). EEPROM unchanged.", right);
        A("Write to device …", DoWrite, "Danger", "09 block writes with read-back. Live path for every change: coding marker " +
          "without reset, then live telegrams. Otherwise marker and reset 1C 00.", right).Margin = new Thickness(0);
        DockPanel.SetDock(right, Dock.Right);
        acts.Children.Add(right);
        acts.Children.Add(left);
        DockPanel.SetDock(acts, Dock.Top);
        root.Children.Add(acts);

        var st = new DockPanel { Margin = new Thickness(16, 4, 16, 6) };
        var stRight = Row(lblLive.M(0, 0, 12), prog);
        DockPanel.SetDock(stRight, Dock.Right);
        st.Children.Add(stRight);
        st.Children.Add(Row(lblBlocks, lblCrc.M(20)));
        DockPanel.SetDock(st, Dock.Top);
        root.Children.Add(st);

        nb.Margin = new Thickness(12, 0, 12, 12);
        root.Children.Add(nb);
        Content = root;

        BuildMixer();
        BuildDelay2();
        BuildLoudness();
        var adv = AddTab("Advanced", nbAdv);
        adv.Header = "Expert";
        adv.Padding = new Thickness(0);
        _tabTarget = nbAdv;                  // detail views of V1 live under Expert
        BuildOverview();
        BuildResponse();
        BuildTarget1();
        BuildMapping();
        BuildLevels();
        BuildTiming();
        BuildCoding();
        BuildFilters();
        BuildRouting();
        BuildDynamics();
        BuildBlocks();
        BuildFirmware();
        BuildLog();
        ApplyProfile();
    }

    TabControl? _tabTarget;

    TabItem AddTab(string title, UIElement content, TabControl? parent = null)
    {
        var t = new TabItem { Header = title, Content = content };
        (parent ?? _tabTarget ?? nb).Items.Add(t);
        tabs[title] = t;
        return t;
    }

    /// <summary>Shows a tab by title (keys are unique; Expert sub-tabs select their parent too).</summary>
    void ShowTab(string title, string? sub = null)
    {
        if (tabs.TryGetValue(title, out var t)) nb.SelectedItem = t;
        if (sub != null && tabs.TryGetValue(sub, out var s) && s.Parent is TabControl tc)
        {
            if (tc == nbAdv) nb.SelectedItem = tabs["Advanced"];
            tc.SelectedItem = s;
        }
    }

    // --------------------------------------------------------- firmware profile --
    FirmwareProfile? EffectiveProfile => Profile ?? (HaveBank ? Firmware.OfflineProfile(Blocks) : null);
    IReadOnlySet<string> Features => EffectiveProfile?.Features ?? Firmware.BmwFeatures;
    bool Has(string feature) => Features.Contains(feature);

    void SetProfile(FirmwareProfile? p)
    {
        bool changed = !Equals(p?.Summary(), Profile?.Summary());
        Profile = p;
        if (changed) Log("Firmware: " + (p != null ? p.Summary() : "no device profile"));
        ShowDevice();
        ApplyProfile();
        RefreshDelay2();
    }

    bool? _rearShown;

    void ApplyProfile()
    {
        var feats = Features;
        tabs["Surround"].Visibility = feats.Contains("surround") ? Visibility.Visible : Visibility.Collapsed;
        tabs["Delay"].Visibility = feats.Contains("delay2") ? Visibility.Visible : Visibility.Collapsed;
        if (nb.SelectedItem is TabItem { Visibility: Visibility.Collapsed }) nb.SelectedIndex = 0;
        bool rear = feats.Contains("rear_delay");
        if (rear != _rearShown)
        {
            _rearShown = rear;
            hdRow.Visibility = rear ? Visibility.Visible : Visibility.Collapsed;
            tvGd.ShowColumn(1, rear);
        }
        ShowDevice();
    }

    void ShowDevice()
    {
        var p = EffectiveProfile;
        var dev = Info != null
            ? $"{Info.Str("sachnummer") ?? "?"}  HW {Info.Str("hw") ?? "?"}  SW {Info.Str("sw") ?? "?"}  DI {Info.Str("di") ?? "?"}  CI {Info.Str("ci") ?? "?"}"
            : "No device";
        lblDev.Text = dev + (p != null ? $"   ·   {p.Name}" : "");
        lblDev.Foreground = p is { Kind: "unknown" } ? Warn : Muted;
    }

    // ---------------------------------------------------------------- plumbing --
    void Log(string s)
    {
        logBox.AppendText(s + "\n");
        logBox.ScrollToEnd();
        try
        {
            // the log box dies with the window; device sessions are kept on disk
            var dir = Path.Combine(S.BackupDir, "studio");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, $"studio_log_{DateTime.Now:yyyyMMdd}.txt"),
                               $"{DateTime.Now:HH:mm:ss.fff} {s}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    void Post(Action a) => Dispatcher.BeginInvoke(a);
    void LogBg(string s) => Post(() => Log(s));
    void ProgressBg(int a, int b) => Post(() => { prog.Maximum = Math.Max(b, 1); prog.Value = a; });

    void SetBusy(bool on)
    {
        Busy = on;
        foreach (var c in busyControls) c.IsEnabled = !on;
        RefreshMixer();   // strip controls follow Busy; a refresh during the job left them disabled
    }

    sealed record Conn(string Port, int Baud, string Parity, int Kind);
    Conn _conn = new("", 9600, "E", 0);

    Conn LineSettings()
    {
        int b = int.TryParse(baud.Text.Trim(), out var v) ? v : 9600;
        return new Conn(port.Text.Trim(), b, (parity.SelectedItem as string) ?? "E", transport.SelectedIndex);
    }

    /// <summary>Runs a device job on a worker; errors are logged and shown, the device backup is dropped.</summary>
    void RunBg(Action job)
    {
        if (Busy) return;
        SetBusy(true);
        _conn = LineSettings();
        Task.Run(() =>
        {
            string? err = null;
            try { job(); }
            catch (Exception e)
            {
                Backup.Clear();
                err = e.Message;
                LogBg("ERROR: " + err);
            }
            Post(() =>
            {
                SetBusy(false);
                prog.Value = 0;
                if (err != null) Dialogs.Error(this, "DSP2-Studio", err);
            });
        });
    }

    ILink OpenLink(int? kind = null)
    {
        var c = _conn;
        if (string.IsNullOrEmpty(c.Port)) throw new InvalidOperationException("No port selected.");
        var ls = new LineSettings(c.Port, c.Baud, Core.LineSettings.ParseParity(c.Parity), S.TimeoutSeconds, S.GapSeconds);
        return S.OpenLink(ls, (kind ?? c.Kind) == 1 ? Transport.Bench : Transport.InCar);
    }

    static readonly string[] Connections = ["In-Car (DS2 over K-Line)", "Bench (INPA adapter on the amplifier K-Bus)"];

    /// <summary>Opens the selected connection and identifies; on no answer tries the other one.</summary>
    (ILink Link, JsonObject Info) ConnectIdent()
    {
        var c = _conn;
        if (string.IsNullOrEmpty(c.Port))
            throw new InvalidOperationException("No COM port selected. Choose the port of the diagnostic adapter (Port field) and try again.");
        var tried = new List<string>();
        foreach (int kind in new[] { c.Kind, 1 - c.Kind })
        {
            ILink link;
            try { link = OpenLink(kind); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                throw new InvalidOperationException($"{c.Port} cannot be opened: {e.Message}\n\nIs INPA, Tool32 or another program " +
                                                    "still using the port, or was the adapter unplugged?");
            }
            try
            {
                var info = Device.Identify(link);
                if (kind != c.Kind)
                {
                    _conn = c with { Kind = kind };
                    Post(() =>
                    {
                        _suppressTransport = true;
                        transport.SelectedIndex = kind;
                        _suppressTransport = false;
                        Log($"Connection switched to {transport.SelectedItem}: only this one answered.");
                    });
                }
                return (link, info);
            }
            catch (TimeoutException e)
            {
                link.Dispose();
                tried.Add($"{Connections[kind]}: {e.Message}");
                LogBg($"{Connections[kind]}: no answer");
            }
            catch
            {
                link.Dispose();
                throw;
            }
        }
        throw new InvalidOperationException(
            $"No answer from the amplifier on {c.Port}.\n\nTried both connections:\n  " + string.Join("\n  ", tried) +
            "\n\nCheck:\n  - the adapter is on this COM port (rescan with ↻),\n  - the amplifier has power (in the car: ignition on),\n" +
            "  - INPA/Tool32 are closed,\n  - on the bench: the adapter is wired to the amplifier K-Bus pin,\n" +
            $"  - line settings 9600 baud, parity E (now {c.Baud}, {c.Parity}).");
    }

    FirmwareProfile DeviceProfile(ILink link, JsonObject info)
    {
        var p = Firmware.Detect(link, info);
        Post(() => SetProfile(p));
        return p;
    }

    bool _suppressTransport;

    void ChangeTransport()
    {
        if (_suppressTransport || !IsLoaded) return;
        Backup.Clear();
        LiveState = null;
        lblLive.Text = "";
        Profile = null;
        ApplyProfile();
        Log("Connection: " + transport.SelectedItem);
    }

    static IEnumerable<string> Ports()
    {
        try { return SerialPort.GetPortNames().Distinct().OrderBy(p => p.Length).ThenBy(p => p); }
        catch { return []; }
    }

    void RefreshPorts()
    {
        var cur = port.Text;
        port.Items.Clear();
        foreach (var p in Ports()) port.Items.Add(p);
        port.Text = cur;
        Log("Ports: " + (port.Items.Count > 0 ? string.Join(", ", port.Items.Cast<string>()) : "none found"));
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (Flashing && !Dialogs.Ask(this, "Write firmware", "Flashing is in progress. Closing aborts it and leaves the device in " +
                                     "the loader (recovery needed).\n\nClose anyway?", warn: true))
            e.Cancel = true;
    }

    bool NeedData()
    {
        if (!HaveBank)
        {
            Dialogs.Info(this, "Note", "No complete filter bank loaded (blocks 0x47 to 0x7D).");
            return false;
        }
        if (Baseline.Count == 0) Baseline = Blocks.Clone();
        return true;
    }

    // ------------------------------------------------------- device and files --
    void DoIdentify() => RunBg(() =>
    {
        var (link, info) = ConnectIdent();
        using (link)
        {
            Post(() => { Info = info; ShowDevice(); });
            LogBg("Ident: " + PyJson.Dumps(info, null, true));
            DeviceProfile(link, info);
        }
    });

    void ReadIfEmpty()
    {
        if (Blocks.Count == 0 && !Busy && !string.IsNullOrEmpty(port.Text)) DoRead();
    }

    void DoRead() => RunBg(() =>
    {
        Backup.Clear();
        var (link, info) = ConnectIdent();
        using (link)
        {
            DeviceProfile(link, info);
            var blocks = Backup.Ensure(link, info, LogBg, ProgressBg).Clone();
            Post(() =>
            {
                Blocks = blocks;
                Info = info;
                Baseline = Blocks.Clone();
                ResetMixerState();
                LiveState = null;
                lblLive.Text = "";
                AutoVehicle();
                RefreshViews();
                Log($"{blocks.Count} blocks read.");
            });
        }
    });

    void DoLoad()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Load coding data", Filter = "Coding dump (*.json;*.epb;*.txt)|*.json;*.epb;*.txt|All files|*.*",
            InitialDirectory = SaveDir(),
        };
        if (dlg.ShowDialog(this) != true) return;
        LoadFile(dlg.FileName);
    }

    public void LoadFile(string path)
    {
        CodingData cd;
        try { cd = CodingFiles.Load(path); }
        catch (Exception e)
        {
            Dialogs.Error(this, "Load", e.Message);
            return;
        }
        Blocks = cd;
        Info = cd.Info;
        Baseline = cd.Clone();
        ResetMixerState();
        Selected = null;
        AutoVehicle();
        RefreshViews();
        Log($"Loaded: {path}  ({cd.Count} blocks)");
    }

    string SaveDir()
    {
        if (_saveDir != null) return _saveDir;
        return Directory.Exists(S.BackupDir) ? S.BackupDir : Environment.CurrentDirectory;
    }

    void DoSave(string[] formats)
    {
        if (Blocks.Count == 0)
        {
            Dialogs.Info(this, "Save", "No data loaded.");
            return;
        }
        var folder = SaveDir();
        bool one = formats.Length == 1;
        var types = new Dictionary<string, string>
        {
            ["json"] = "Coding data (JSON)|*.json", ["epb"] = "INPA/NCS coding text|*.epb", ["bin"] = "Block image|*.bin",
        };
        var dlg = new SaveFileDialog
        {
            Title = one ? "Save as" : "Save as (base name, all three formats)", InitialDirectory = folder,
            FileName = CodingFiles.SuggestName(Info, "Backup", folder, formats.Select(f => "." + f)),
            Filter = (one ? types[formats[0]] + "|" : "") + "All files|*.*", AddExtension = one,
            DefaultExt = one ? "." + formats[0] : "",
        };
        if (dlg.ShowDialog(this) != true) return;
        _saveDir = Path.GetDirectoryName(dlg.FileName);
        var p = dlg.FileName;
        var ext = Path.GetExtension(p).TrimStart('.').ToLowerInvariant();
        var basePath = CodingFiles.Formats.Contains(ext) ? p[..^(ext.Length + 1)] : p;
        var cd = Blocks.Clone();
        cd.Info = Info;
        foreach (var f in CodingFiles.Save(basePath, cd, formats)) Log("Written: " + f);
    }

    void DoReset()
    {
        if (Baseline.Count == 0)
        {
            Dialogs.Info(this, "Note", "No reference state.");
            return;
        }
        if (!Dialogs.Ask(this, "Revert", "Discard all edits and restore the last loaded or stored state?")) return;
        Blocks = Baseline.Clone();
        ResetMixerState();
        Log("All edits discarded.");
        RefreshViews();
    }

    void AutoVehicle()
    {
        if (!HaveBank) return;
        if (Mapping.VehicleFromCoding(Blocks) is { } v) Log($"Vehicle {v} from the coding (block 45 / C02 bank).");
    }

    bool PrepareWrite()
    {
        var r = Bank.CheckCrc(Blocks);
        if (r == null)
            return Dialogs.Ask(this, "CRC", "Blocks 47..7D are incomplete; the filter bank CRC cannot be checked.\n\nContinue anyway?");
        if (r.Value.Calc != r.Value.Stored)
        {
            if (!Dialogs.Ask(this, "Fix CRC", $"Filter bank CRC does not match.\n\nstored:  {Fmt.Hx(r.Value.Stored, 6)}\n" +
                             $"correct: {Fmt.Hx(r.Value.Calc, 6)}\n\nWithout the fix the device runs in limp mode (only out 0, unfiltered). Fix now?"))
                return false;
            var (o, n) = Bank.FixCrc(Blocks)!.Value;
            Log($"Filter bank CRC {Fmt.Hx(o, 6)} -> {Fmt.Hx(n, 6)} fixed.");
            RefreshViews();
        }
        var cycles = Bank.RoutingCycles(Blocks);
        if (cycles.Count > 0)
        {
            Dialogs.Error(this, "Routing", "Routing contains a loop (" + string.Join(" → ", cycles[0].Select(n => $"bq{n}")) +
                                           "): feedback. Write cancelled.");
            return false;
        }
        if (Has("delay2") && DelayMod.State(Blocks).Marked)
        {
            var issues = DelayMod.ReservedConflicts(Blocks);
            if (issues.Count > 0)
            {
                Dialogs.Error(this, "Delay", "Records bq36–39 are reserved for the delay:\n" + string.Join("\n", issues.Take(6)));
                return false;
            }
        }
        if (HaveBaseBank && Bank.RoutingChanged(Blocks, Baseline) &&
            !Dialogs.Ask(this, "Routing", "Routing differs from the loaded state (Advanced → Routing, yellow). Keep a backup of the original.\n\nWrite?"))
            return false;
        return true;
    }

    TransferPlan TransferPlanFor(CodingData? target = null, bool full = false)
        => Transfer.Plan(Features, Baseline.Count > 0 ? Baseline : Blocks, target ?? Blocks, LiveState, Fs, limiter: full, full: full);

    void DoWrite()
    {
        const string title = "Write to device";
        if (Busy) return;
        if (Blocks.Count == 0) { Dialogs.Info(this, title, "No data loaded."); return; }
        if (string.IsNullOrEmpty(port.Text)) { Dialogs.Error(this, title, "No port selected."); return; }
        if (!PrepareWrite()) return;
        TransferPlan p;
        try
        {
            p = TransferPlanFor();
            Transfer.CheckDevice(Features, Blocks);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            Dialogs.Error(this, title, e.Message);
            return;
        }
        var how = p.Restart.Count > 0
            ? "Coding marker and reset 1C 00 follow; the restart reloads all parameters."
            : "The device keeps running: coding marker without reset, then the live telegrams apply the stored state.";
        if (!Dialogs.Ask(this, title, $"{p.Describe()}\n\nEvery block is read back after writing. {how}\n\nWrite?")) return;
        var snapshot = Blocks.Clone();
        var live = LiveState?.Clone();
        double fs = Fs;
        RunBg(() =>
        {
            string? mode;
            using (var link = OpenLink())
            {
                var info = Device.Identify(link);
                var prof = DeviceProfile(link, info);
                Transfer.CheckDevice(prof.Features, snapshot);
                var stored = Backup.Ensure(link, info, LogBg);
                var plan = Transfer.Plan(prof.Features, stored, snapshot, live, fs);
                mode = Transfer.Store(link, snapshot, plan, Backup, info, LogBg, ProgressBg, prof.Features);
            }
            if (mode != null)
                Post(() =>
                {
                    Baseline = snapshot.Clone();
                    LiveState = null;
                    lblLive.Text = "";
                    RefreshViews();
                });
        });
    }

    bool LiveReady(string title)
    {
        if (Busy) return false;
        if (!HaveBaseBank || !HaveBank) { Dialogs.Error(this, title, "No complete loaded bank to return to."); return false; }
        if (string.IsNullOrEmpty(port.Text)) { Dialogs.Error(this, title, "No port selected."); return false; }
        return true;
    }

    void SetLiveState(CodingData? s)
    {
        LiveState = s;
        lblLive.Text = s == null ? "" : "● DSP runs a live state (not stored)";
    }

    void LiveRun(List<LiveStep> steps, CodingData? after, string doneText)
    {
        var baseData = Baseline.Clone();
        var check = after ?? baseData;
        var planned = Features.ToHashSet();
        RunBg(() =>
        {
            using (var link = OpenLink())
            {
                var info = Device.Identify(link);
                var prof = DeviceProfile(link, info);
                Transfer.CheckDevice(prof.Features, check);
                if (!prof.Features.SetEquals(planned))
                    throw new InvalidOperationException($"Detected firmware ({prof.Name}) differs from the menu profile the telegrams were " +
                                                        "planned for. Nothing sent; check the menu and send again.");
                Transfer.SendChecked(link, baseData, steps, LogBg);
            }
            Post(() => { SetLiveState(after); Log(doneText); });
        });
    }

    void DoLiveBank()
    {
        const string title = "Send live";
        if (!LiveReady(title)) return;
        TransferPlan p;
        try
        {
            p = TransferPlanFor();
            Transfer.CheckDevice(Features, Blocks);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            Dialogs.Error(this, title, $"Refused: {e.Message}");
            return;
        }
        if (p.LiveError != null) { Dialogs.Error(this, title, $"No live path: {p.LiveError}\n\nUse Write (stores and restarts)."); return; }
        if (p.Live.Count == 0) { Dialogs.Info(this, title, "The DSP already runs this state."); return; }
        var notes = p.Notes;
        if (!Dialogs.Ask(this, title,
                $"Send the edited state live via {port.Text}?\n\n{p.Live.Count} telegram(s): " +
                string.Join(", ", p.Live.Take(8).Select(s => s.Text)) + (p.Live.Count > 8 ? " …" : "") + "\n" +
                (notes.Count > 0 ? string.Join("\n", notes.Take(10)) + (notes.Count > 10 ? "\n…" : "") + "\n" : "") +
                $"\nChecked: no loop, filters stable, each filter and DAC channel at most {Fmt.F(Live.MaxGainDb, 0, true)} dB louder. " +
                "Before sending: ident, firmware profile, device bank = loaded bank.\n\nDSP RAM only; EEPROM unchanged until Write. Start at low volume."))
            return;
        LiveRun(p.Live, Blocks.Clone(), "Sent live. Return: 'Live restore'.");
    }

    void DoLiveRestore()
    {
        const string title = "Live restore";
        if (!LiveReady(title)) return;
        TransferPlan p;
        try
        {
            p = Transfer.Plan(Features, Baseline, Baseline, null, Fs, limiter: true, full: true);
            if (p.LiveError != null) throw new ArgumentException(p.LiveError);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            Dialogs.Error(this, title, e.Message);
            return;
        }
        if (!Dialogs.Ask(this, title, $"Resend the loaded (stored) state live via {port.Text}?\n\n{p.Live.Count} telegrams: routing, " +
                         "40 records, sum path, channel flags, DAC levels" + (Has("delay2") ? ", delay" : "") +
                         ".\nA restart restores the stored state as well."))
            return;
        LiveRun(p.Live, null, "Stored state resent live.");
    }
}
