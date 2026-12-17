using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Dsp2.Core;

namespace Dsp2.Studio;

public sealed partial class MainWindow
{
    /// <summary>Test aid (--shots DIR): renders every tab to a PNG in-process, then closes.</summary>
    public async Task Shots(string dir)
    {
        Directory.CreateDirectory(dir);
        int i = 0;
        foreach (var (key, tab) in tabs.ToList())
        {
            if (key == "Advanced") continue;
            if (tab.Parent == nbAdv) { nb.SelectedItem = tabs["Advanced"]; nbAdv.SelectedItem = tab; }
            else nb.SelectedItem = tab;
            if (tab.Visibility != Visibility.Visible) continue;
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(300);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Save(this, Path.Combine(dir, $"{++i:00}_{key.Replace('/', '_').Replace(' ', '_')}.png"));
        }
        if (HaveBank && tabs.ContainsKey("Dynamics"))
        {
            ShowTab("Advanced", "Dynamics");
            dyScroll.ScrollToEnd();
            await Task.Delay(300);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Save(this, Path.Combine(dir, $"{++i:00}_Dynamics_lower.png"));
            dyScroll.ScrollToHome();
            var before = Blocks.Clone();
            ApplyCompressor(); ApplyLimiter(); ApplyTone();
            bool same = before.Numbers.All(n => before[n].AsSpan().SequenceEqual(Blocks[n]));
            Log($"Shots: Apply without changes left the data {(same ? "unchanged" : "CHANGED")}.");
            MapEdit("GAE map", m => m.Select(v => Dynamics.EncodeDb(Dynamics.DecodeDb(v) * 0.5)).ToArray(), "scaled by 0.5 (shots)");
            CompressorOff();
            Blocks = before; RefreshViews();
        }
        if (HaveBank && tabs.ContainsKey("Overview") && strips.Count > 0)
        {
            nb.SelectedItem = tabs["Overview"];
            // a muted output would raise a modal "Unmute the output first." and stall the run
            int xoOut = new[] { 10, 11 }.Concat(Enumerable.Range(0, 10)).FirstOrDefault(k => !Bank.IsOutputMuted(Blocks, k), -1);
            SelectOut(Math.Max(xoOut, 0));
            var xo = xoOut >= 0 ? CrossoverDialog(xoOut, false) : null;
            if (xo != null)
            {
                xo.Show();
                await Task.Delay(500);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Save(xo, Path.Combine(dir, $"{++i:00}_Crossover_dialog.png"));
                xo.Close();
            }
            var cp = CopyDialog(2)!;
            cp.Show();
            await Task.Delay(500);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Save(cp, Path.Combine(dir, $"{++i:00}_Copy_dialog.png"));
            cp.Close();
            Edit("Crossover", cd => Crossover.Apply(cd, 10, false, new XoSpec(XoKind.LinkwitzRiley, 24, 80), ReservedRecs, Fs));
            int eq = Bank.SignalGraph(Blocks)[4].Chain[^1];
            DropRecord(eq, 2, 0);
            SelectOut(10);
            await Task.Delay(300);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Save(this, Path.Combine(dir, $"{++i:00}_Overview_after_edits.png"));
            // sum curve: left side, then both subwoofers
            sumOuts.Clear(); sumOuts.UnionWith(Playing().Where(k => k % 2 == 0)); RefreshSumBar(); DrawMixPlot();
            await Task.Delay(300);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Save(this, Path.Combine(dir, $"{++i:00}_Overview_sum_left.png"));
            sumDelay = false; RefreshSumBar(); DrawMixPlot();
            await Task.Delay(300);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Save(this, Path.Combine(dir, $"{++i:00}_Overview_sum_left_nodelay.png"));
            sumDelay = true;
            sumOuts.Clear(); sumOuts.UnionWith([10, 11]); RefreshSumBar(); DrawMixPlot();
            await Task.Delay(300);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Save(this, Path.Combine(dir, $"{++i:00}_Overview_sum_subs.png"));
            sumOuts.Clear(); RefreshSumBar(); DrawMixPlot();
        }
        if (HaveBank && strips.Count > 8)
        {
            // invert keeps the filter types readable; the button state comes from the data
            var before = Blocks.Clone();
            ToggleInvert(8);
            Log($"Shots: output 8 inverted = {Mixer.IsInverted(Blocks, 8)}, LP = {Crossover.Find(Blocks, 8, false, Fs).Text}, " +
                $"chain = {string.Join(" | ", Bank.SignalGraph(Blocks)[8].Chain.Select(n => Rows().First(r => r.N == n).Short))}");
            await Task.Delay(300);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Save(this, Path.Combine(dir, $"{++i:00}_Overview_inverted8.png"));
            ToggleInvert(8);
            Log($"Shots: invert twice restores the data: {before.Numbers.All(n => before[n].AsSpan().SequenceEqual(Blocks[n]))}");
            // bass path slot onto Remove: pass-through
            int slot = Bank.DecodeTailFilters(Blocks, Fs).Take(6).First(t => t.Type != FilterType.Identity).N;
            RemoveRecord(slot);
            Log($"Shots: bass slot {slot} after Remove: {Biquad.Analyse(Bank.FilterCoeffs(Blocks, slot), Fs).Type}");
            SelectOut(11);
            await Task.Delay(300);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Save(this, Path.Combine(dir, $"{++i:00}_Overview_bass_slot_removed.png"));
            Blocks = before; RefreshViews();
            int hpRec = Crossover.Find(Blocks, 0, true, Fs).Members.FirstOrDefault(-1);
            if (hpRec >= 0)
            {
                SelectOut(0);
                OpenEditor(hpRec);
                await Task.Delay(500);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                foreach (var w in OwnedWindows.OfType<Editor>().ToList()) { Save(w, Path.Combine(dir, $"{++i:00}_Editor_hp_out0.png")); w.Close(); }
            }
        }
        if (HaveBank)
        {
            var ed = new Editor(this, Bank.RecordOutputs(Blocks).Select((o, n) => (o, n)).First(x => x.o.Count > 0).n);
            ed.Show();
            await Task.Delay(500);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Save(ed, Path.Combine(dir, $"{++i:00}_Editor.png"));
            ed.Close();
        }
        foreach (var (name, w) in new[]
                 {
                     ("Dialog_build_mod", Dialogs.Preview("Build mod firmware", BuildModText(ModPatch.BuiltIn[^1]), false)),
                     ("Dialog_flash_incar", Dialogs.Preview("Write firmware", InCarFlashText, true)),
                 })
        {
            w.Show();
            await Task.Delay(400);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Save(w, Path.Combine(dir, $"{++i:00}_{name}.png"));
            w.Close();
        }
        File.WriteAllText(Path.Combine(dir, "log.txt"), logBox.Text);
    }

    static void Save(Window w, string path)
    {
        var root = (FrameworkElement)w.Content;
        var m = root.Margin;
        var r = new Rect(0, 0, root.ActualWidth + m.Left + m.Right, root.ActualHeight + m.Top + m.Bottom);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(w.Background, null, r);
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
                                                     ViewboxUnits = BrushMappingMode.Absolute, Viewbox = r }, null, r);
        }
        var bmp = new RenderTargetBitmap((int)r.Width, (int)r.Height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(path);
        enc.Save(f);
    }
}
