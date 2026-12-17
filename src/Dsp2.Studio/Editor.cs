using System.Windows;
using System.Windows.Controls;
using Dsp2.Core;
using static Dsp2.Studio.Ui;

namespace Dsp2.Studio;

public sealed partial class MainWindow
{
    /// <summary>Parametric filter editor with preview.</summary>
    sealed class Editor : Window
    {
        // detected type -> design type used when f0/Q/gain are edited
        static readonly Dictionary<FilterType, FilterType> DesignOf = new()
        {
            [FilterType.HighPass] = FilterType.HighPass, [FilterType.HpLike] = FilterType.HighPass, [FilterType.LowPass] = FilterType.LowPass,
            [FilterType.PeakEq] = FilterType.PeakEq, [FilterType.BandPass] = FilterType.BandPass,
            [FilterType.Identity] = FilterType.PassThrough, [FilterType.Constant] = FilterType.PassThrough,
        };

        readonly MainWindow app;
        readonly int n;
        readonly Coeffs orig;
        Coeffs cur;
        Coeffs? nw;
        readonly List<int> outputs;
        readonly ComboBox cbTyp;
        readonly TextBox f0, qv, gain;
        readonly TextBlock msg, coef;
        readonly Button btnApply, btnLive;
        readonly Canvas canvas;
        readonly Plot plot;
        bool _suppress;

        public Editor(MainWindow app, int n)
        {
            this.app = app;
            this.n = n;
            orig = Bank.FilterCoeffs(app.HaveBaseBank ? app.Baseline : app.Blocks, n);
            cur = Bank.FilterCoeffs(app.Blocks, n);
            var row = app.Rows().First(r => r.N == n);
            var rr = row.R;
            outputs = rr.Tag != null ? rr.Outputs.ToList()
                : Bank.SignalGraph(app.Blocks).Where(o => (rr.Role ?? "").StartsWith("Summen") && o.Source.IsSum).Select(o => o.Output).ToList();

            Title = $"Edit filter bq{n}";
            Owner = app;
            Width = 920;
            Height = 680;
            Background = Bg;
            Foreground = Fg;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var left = new DockPanel { Width = 240, Margin = new Thickness(14), LastChildFill = false };
            var top = new StackPanel();
            DockPanel.SetDock(top, Dock.Top);
            left.Children.Add(top);
            top.Children.Add(Head($"bq{n}" + (rr.Tag != null ? $"  ·  source {rr.Src}" : $"  ·  {Names.Display(rr.Role)}")));
            top.Children.Add(Note("Output: " + (outputs.Count > 0 ? string.Join(',', outputs) : "none (no effect)")));

            cbTyp = Combo([], -1, 200);
            ResetType();
            cbTyp.SelectionChanged += (_, _) => { if (!_suppress) UpdatePreview(); };
            f0 = Entry(row.F0 is { } f && f != 0 ? Fmt.F(f, 1) : "1000", 200);
            qv = Entry(row.Q is { } q && q != 0 ? Fmt.F(q, 3) : "0.707", 200);
            gain = Entry(row.Type == FilterType.PeakEq ? Fmt.F(row.Gain, 2) : "0", 200);
            foreach (var (label, el, hint) in new (string, FrameworkElement, string)[]
                     {
                         ("Type", cbTyp, "* = current: keeps the current coefficients exactly (type as detected); other types are designed from " +
                                         "f0/Q/gain (RBJ cookbook). Editing f0/Q/gain switches to the matching design type."),
                         ("f0 / Hz", f0, "Corner or centre frequency, below fs/2."),
                         ("Q", qv, "Quality factor; 0.707 = Butterworth for 2nd order."),
                         ("Gain / dB", gain, "Peak and shelf types only."),
                     })
            {
                top.Children.Add(Text(label).M(0, 12, 0, 2));
                el.HorizontalAlignment = HorizontalAlignment.Left;
                top.Children.Add(el.Tip(hint));
                if (el is TextBox tb) tb.TextChanged += (_, _) => ParamEdited();
            }
            top.Children.Add(Note("* = current coefficients, kept exactly. Start values are estimated from the coefficients (Q = pole quality). " +
                                  "Source and routing stay unchanged.").M(0, 14, 0, 0));
            msg = Text("", wrap: true);
            top.Children.Add(msg.M(0, 10, 0, 0));
            coef = Text("");
            coef.FontFamily = Mono;
            top.Children.Add(coef.M(0, 8, 0, 0));

            btnApply = Btn("Apply", Apply, "Accent", "Write the quantised coefficients into the loaded data.");
            var btns = Row(btnApply, Btn("Loaded state", Revert, tip: "Restore this record from the loaded state."), Btn("Close", Close));
            btnLive = Btn("Test live …", () => LiveSend(false), tip: "1C 22: this record into DSP 2 RAM. EEPROM unchanged.");
            var live = Row(btnLive, Btn("Restore live …", () => LiveSend(true), tip: "1C 22 with the stored record."));
            var liveNote = Note("Live (1C 22): DSP RAM only, until the next filter reload. Checked first: ident and device bank = loaded bank.");
            foreach (var e in new FrameworkElement[] { btns.M(0, 12, 0, 0), live.M(0, 12, 0, 0), liveNote })
            {
                DockPanel.SetDock(e, Dock.Bottom);
                left.Children.Add(e);
            }

            canvas = new Canvas { Background = PanelBg, ClipToBounds = true, Margin = new Thickness(0, 14, 14, 14) };
            plot = new Plot(canvas) { DbMin = -36, DbMax = 18 };
            canvas.SizeChanged += (_, _) => UpdatePreview();
            var root = new DockPanel();
            DockPanel.SetDock(left, Dock.Left);
            root.Children.Add(left);
            root.Children.Add(canvas);
            Content = root;
        }

        FilterType Detected => Biquad.Analyse(cur, app.Fs).Type;
        string LoadedLabel => "* " + Detected.Display();
        bool KeepCurrent => cbTyp.SelectedIndex <= 0;

        void ResetType()
        {
            _suppress = true;
            cbTyp.Items.Clear();
            cbTyp.Items.Add(LoadedLabel);
            foreach (var t in FilterTypes.DesignTypes) cbTyp.Items.Add(t.Display());
            cbTyp.SelectedIndex = 0;
            _suppress = false;
        }

        void ParamEdited()
        {
            if (cbTyp == null || gain == null) return;             // during construction
            if (KeepCurrent && DesignOf.TryGetValue(Detected, out var d))
            {
                _suppress = true;
                cbTyp.SelectedIndex = 1 + Array.IndexOf(FilterTypes.DesignTypes, d);
                _suppress = false;
            }
            UpdatePreview();
        }

        Coeffs Candidate()
            => KeepCurrent ? cur : Biquad.Design(FilterTypes.DesignTypes[cbTyp.SelectedIndex - 1], ParseD(f0.Text), ParseD(qv.Text), ParseD(gain.Text), app.Fs);

        void UpdatePreview()
        {
            if (plot == null) return;
            double fs = app.Fs;
            var freqs = app.Freqs.Where(f => f < fs / 2).ToArray();
            var p = plot;
            p.Grid();
            p.Curve(freqs, Biquad.ChainResponseDb([orig], freqs, fs), Muted, 1, [3, 3]);
            try
            {
                nw = Biquad.Quantize(Candidate()).Q;
                msg.Text = "● representable and stable";
                msg.Foreground = Ok;
                btnApply.IsEnabled = btnLive.IsEnabled = true;
            }
            catch (Exception e) when (e is ArgumentException or FormatException or DivideByZeroException or OverflowException)
            {
                nw = null;
                msg.Text = "● " + e.Message;
                msg.Foreground = Err;
                btnApply.IsEnabled = btnLive.IsEnabled = false;
                return;
            }
            var q = nw.Value;
            coef.Text = string.Join("\n", new[] { "b0", "b1", "b2", "a1", "a2" }.Zip(q.ToArray(), (a, v) => $"{a,-3}{Fmt.F(v, 7, true)}"));
            foreach (var k in outputs.Take(1))
            {
                var chain = Bank.OutputChainCoeffs(app.Blocks, k);
                var trial = app.Blocks.Clone();
                Bank.SetFilterCoefficients(trial, n, q);
                p.Curve(freqs, Biquad.ChainResponseDb(Bank.OutputChainCoeffs(trial, k), freqs, fs), OutColors[k], 2);
                p.Curve(freqs, Biquad.ChainResponseDb(chain, freqs, fs), OutColors[k], 1, [2, 4]);
            }
            p.Curve(freqs, Biquad.ChainResponseDb([q], freqs, fs), Fg, 2);
            var w = p.Size.W;
            Draw.Label(canvas, w - 20, 24, "white: new filter · grey: loaded" + (outputs.Count > 0 ? $" · colour: output {outputs[0]} new/before" : ""),
                       Muted, FontS, 1);
        }

        void Apply()
        {
            if (nw is not { } q) return;
            Bank.SetFilterCoefficients(app.Blocks, n, q);
            cur = q;
            app.Log($"bq{n}: {cbTyp.SelectedItem} applied ({string.Join(", ", q.ToArray().Select(v => Fmt.F(v, 6, true)))}).");
            ResetType();
            app.RefreshViews();
        }

        void Revert()
        {
            if (!app.HaveBaseBank) return;
            Bank.RestoreFilter(app.Blocks, app.Baseline, n);
            cur = Bank.FilterCoeffs(app.Blocks, n);
            ResetType();
            app.Log($"bq{n} reverted to the loaded state.");
            app.RefreshViews();
            UpdatePreview();
        }

        /// <summary>1C 22 with the same checks as dsp2 live-record.</summary>
        void LiveSend(bool restore)
        {
            var bse = app.Baseline;
            var title = restore ? "Restore live" : "Test live";
            if (!app.HaveBaseBank) { Dialogs.Error(this, title, "No loaded filter bank to return to."); return; }
            if (string.IsNullOrWhiteSpace(app.port.Text)) { Dialogs.Error(this, title, "No port selected."); return; }
            if (app.Busy) { Dialogs.Info(this, title, "Another operation is running."); return; }
            var o = Bank.FilterCoeffs(bse, n);
            Coeffs? sendQ = restore ? o : nw;
            if (sendQ is not { } send) return;
            // the return path sends only the stored record: no gain limit
            double limit = send == o ? double.PositiveInfinity : Live.MaxGainDb;
            byte[] coeff;
            double peak;
            byte src;
            try
            {
                (coeff, peak) = Live.RecordCheck(send, app.Fs, limit);
                src = Live.RecordData(bse, n).Src;
            }
            catch (ArgumentException e) { Dialogs.Error(this, title, "Refused: " + e.Message); return; }
            var what = double.IsPositiveInfinity(limit) ? "stored record of the loaded bank" : $"edited filter ({cbTyp.SelectedItem})";
            if (!Dialogs.Ask(this, title, $"Send bq{n} live to DSP 2 via {app.port.Text}?\n\n{what}\nsource {src:X2}, output " +
                                          (outputs.Count > 0 ? string.Join(',', outputs) : "-") + "\n" +
                                          $"stable, peak gain {Fmt.F(peak, 1, true)} dB" +
                                          (double.IsPositiveInfinity(limit) ? "" : $" (limit {Fmt.F(limit, 1, true)} dB)") + "\n" +
                                          $"Telegram: {Hex.Upper(Live.RecordFrame(n, src, coeff))}\n\n" +
                                          "Checked first: ident (diagnostic session) and device bank = loaded bank. DSP RAM only, EEPROM unchanged; " +
                                          "valid until the next filter reload."))
                return;
            var snapshot = bse.Clone();
            var after = (app.LiveState ?? bse).Clone();
            Bank.Poke(after, Bank.CoeffOffset(n), coeff);
            app.RunBg(() =>
            {
                using var link = app.OpenLink();
                var resp = Live.SendRecordChecked(link, snapshot, n, coeff, "the loaded bank", app.LogBg);
                bool same = Bank.Stream(after)!.AsSpan().SequenceEqual(Bank.Stream(snapshot));
                app.Post(() =>
                {
                    app.SetLiveState(same ? null : after);
                    app.Log($"bq{n} sent live ({(restore ? "stored" : "new")}), answer {Hex.Upper(resp)}. Return: Restore live.");
                });
            });
        }
    }
}
