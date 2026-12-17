using System.Globalization;
using System.Windows;
using System.Windows.Threading;

namespace Dsp2.Studio;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        DispatcherUnhandledException += OnError;
        base.OnStartup(e);
        bool bench = e.Args.Any(a => a is "--bench" or "--kbus");
        int si = Array.IndexOf(e.Args, "--shots");
        var args = e.Args.Where((a, i) => !a.StartsWith("--") && (si < 0 || i != si + 1)).ToList();
        var w = new MainWindow(bench) { AutoRead = args.Count == 0 && si < 0 };
        w.Show();
        // optional coding file to open (e.g. drag onto the exe)
        if (args.FirstOrDefault() is { } file) w.LoadFile(file);
        if (si >= 0 && si + 1 < e.Args.Length)
            w.Dispatcher.InvokeAsync(async () => { await w.Shots(e.Args[si + 1]); Shutdown(); }, DispatcherPriority.ApplicationIdle);
    }

    static void OnError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Dialogs.Error(Current?.MainWindow, "DSP2-Studio", e.Exception.Message);
        e.Handled = true;
    }
}
