using System.Windows;
using System.Windows.Threading;

namespace Orbit;
static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--test"]) return Checks.Run();
        if (args is ["--verify-sync"])
        {
            try { LocalHistory.Verify(Settings.Load().Profiles.ToArray()); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 62; }
        }
        if (args is ["--preview"]) return Checks.Preview();
        if (args is ["--preview-compact"]) return Checks.Preview(true);
        if (args is ["--preview-settings"]) return Checks.Preview(options: true);
        if (args is ["--check"]) return Checks.Integration().GetAwaiter().GetResult();
        if (args is ["--check-quit"]) return Checks.QuitTest().GetAwaiter().GetResult();
        if (args is ["--retire-hidden"]) return RetireHidden().GetAwaiter().GetResult();
        if (args is ["--check-windows"]) return Checks.Windows().GetAwaiter().GetResult();
        var silent = args.Contains("--tray");
        using var mutex = new Mutex(true, @"Local\Orbit-Codex-App-1", out bool first);
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Orbit-Codex-Show-1");
        if (!first)
        {
            if (!silent) signal.Set();
            return 0;
        }
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var window = new MainWindow(Settings.Load());
            var show = ThreadPool.RegisterWaitForSingleObject(signal, (_,_) =>
                app.Dispatcher.InvokeAsync(window.Reveal), null, Timeout.Infinite, false);
            if (!silent) window.Reveal();
            app.Dispatcher.InvokeAsync(window.Start, DispatcherPriority.Background);
            var code = app.Run();
            show.Unregister(null);
            return code;
        }
        catch (Exception e)
        {
            if (!silent) MessageBox.Show(e.GetBaseException().Message, "Shift");
            return 1;
        }
    }
    static async Task<int> RetireHidden()
    {
        var desktop = await Desktop.Find();
        var profiles = Settings.Load().Profiles;
        var ok = await desktop.LeaveOnly(profiles, Guid.Empty, default, hiddenOnly: true);
        var ids = await desktop.Windows(profiles);
        if (ids.TryGetValue(Guid.Empty, out int id)) await desktop.Open(Profile.Main, id, launch: false);
        return ok ? 0 : 45;
    }
}
