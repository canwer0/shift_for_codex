using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Orbit;
static class Checks
{
    public static async Task<int> QuitTest()
    {
        var desktop = await Desktop.Find();
        var test = new Profile(Guid.NewGuid(), "Shift test");
        Console.Error.WriteLine(test.Directory);
        if (Directory.Exists(test.Directory)) return 41;
        await desktop.Open(test);
        await Task.Delay(5500);
        var ids = await desktop.Windows([test]);
        if (!ids.TryGetValue(test.Id, out var id)) return 42;
        Console.Error.WriteLine($"Test window pid={id}");
        var second = new Profile(Guid.NewGuid(), "Shift test 2");
        Console.Error.WriteLine(second.Directory);
        if (Directory.Exists(second.Directory)) return 45;
        Profile[] pair = [test,second];
        if (!await desktop.LeaveOnly(pair, second.Id, default)) return 43;
        if ((await desktop.Windows(pair)).Count != 0) return 44;
        await desktop.Open(second);
        await Task.Delay(5500);
        ids = await desktop.Windows(pair);
        if (ids.Count != 1 || !ids.TryGetValue(second.Id, out int other)) return 46;
        Console.Error.WriteLine($"Test window pid={other}");
        if (!await desktop.QuitProfile(second, other, default)) return 47;
        return (await desktop.Windows(pair)).Count == 0 ? 0 : 48;
    }
    public static async Task<int> Windows()
    {
        var desktop = await Desktop.Find();
        var ids = await desktop.Windows(Settings.Load().Profiles);
        bool Visible(int id)
        {
            using var p = Process.GetProcessById(id);
            return p.MainWindowHandle != 0;
        }
        if (ids.Count < 2 || !ids.Values.All(Visible)) return 31;
        try
        {
            var current = ProfileWindows.Arrange(ids, null);
            await Task.Delay(450);
            if (current == null || ids.Values.Count(Visible) != 1 || !Visible(ids[current.Value])) return 32;
            var other = ids.First(x => x.Key != current);
            if (ProfileWindows.Reveal(other.Value) == 0) return 33;
            await Task.Delay(450);
            if (!Visible(other.Value)) return 34;
            ProfileWindows.Arrange(ids, other.Key);
            await Task.Delay(450);
            if (ids.Values.Count(Visible) != 1 || !Visible(other.Value)) return 35;
            ProfileWindows.Reveal(ids[current.Value]);
            await Task.Delay(350);
            ProfileWindows.Arrange(ids, current);
            await Task.Delay(350);
            if (ids.Values.Count(Visible) != 1 || !Visible(ids[current.Value])) return 36;
        }
        finally { ProfileWindows.RestoreAll(); }
        await Task.Delay(400);
        return ids.Values.All(Visible) ? 0 : 37;
    }
    public static int Preview(bool compact = false, bool options = false)
    {
        var app = new Application();
        var data = new Settings { Profiles = [Profile.Main, new Profile(Guid.NewGuid(), "Рабочий"), new Profile(Guid.NewGuid(), "Студия")] };
        if (compact)
        {
            data.Profiles[0] = Profile.Main with { Name = "Профиль с очень длинным названием" };
            data.Profiles.Add(new Profile(Guid.NewGuid(), "Запасной"));
            data.Automatic = false;
            data.DarkTheme = true;
        }
        var window = new MainWindow(data, true);
        if (options) window.OptionsTab.IsChecked = true;
        var content = (FrameworkElement)window.Content;
        var size = options ? new Size(746, 520) :
            compact ? new Size(window.MinWidth, 746) : new Size(window.Width, window.Height);
        var scale = compact ? 1.5 : 1;
        VisualTreeHelper.SetRootDpi(window, new DpiScale(scale, scale));
        content.Measure(size);
        content.Arrange(new Rect(size));
        content.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)(scale*size.Width), (int)(scale*size.Height),
            96*scale, 96*scale, PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(window.Background, null, new Rect(size));
            context.DrawRectangle(new VisualBrush(content), null,
                new Rect(content.Margin.Left, content.Margin.Top, content.ActualWidth, content.ActualHeight));
        }
        bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(options ? "preview-settings.png" : compact ? "preview-compact.png" : "preview.png");
        encoder.Save(file);
        app.Shutdown();
        return 0;
    }

    // Exercise WPF bindings off screen. Preview mode never saves settings or starts polling.
    static int CheckPanel()
    {
        var app = new Application();
        try
        {
            var data = new Settings();
            var panel = new MainWindow(data, preview: true);
            void Layout(double width)
            {
                var size = new Size(width, panel.MinHeight);
                panel.Layout.Measure(size);
                panel.Layout.Arrange(new Rect(size));
                panel.Layout.UpdateLayout();
            }
            static void Toggle(ToggleButton button)
            {
                button.SetCurrentValue(ToggleButton.IsCheckedProperty, button.IsChecked != true);
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            Layout(panel.MinWidth);
            if (!MainWindow.GetCompact(panel.Cards) || panel.Intro.Visibility != Visibility.Visible) return 71;
            Toggle(panel.QuickAuto);
            if (data.Automatic || panel.Auto.IsChecked != false) return 72;
            panel.OptionsTab.IsChecked = true;
            Layout(750);
            if (panel.QuickAuto.Visibility != Visibility.Collapsed || panel.Navigation.Width < 100) return 73;
            Toggle(panel.Auto);
            Toggle(panel.Single);
            if (!data.Automatic || panel.QuickAuto.IsChecked != true || data.SingleInstance) return 74;
            var light = panel.Background;
            Toggle(panel.DarkMode);
            if (!data.DarkTheme || light == panel.Background) return 75;
            panel.Theme.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            panel.ProfilesTab.IsChecked = true;
            Layout(panel.Width);
            if (data.DarkTheme || panel.DarkMode.IsChecked != false || MainWindow.GetCompact(panel.Cards)) return 76;
            return 0;
        }
        finally { app.Shutdown(); }
    }

    public static int Run()
    {
        const string current = @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1215.2850.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe";
        var old = current.Replace("1215.2850","1212.4238");
        if (!Desktop.MatchesPackage(current,old) ||
            Desktop.MatchesPackage(current,old.Replace("2p2nqsd0c76g0","other")) ||
            Desktop.MatchesPackage(current,old.Replace("ChatGPT.exe",@"resources\codex.exe")) ||
            Desktop.MatchesPackage(current,old.Replace("C:", "D:"))) return 14;
        Usage Parse(string json)
        {
            using var d = JsonDocument.Parse(json);
            return Usage.Parse(d.RootElement, "one@example.org", "pro");
        }
        var test = new Settings();
        var next = new Profile(Guid.NewGuid(), "Second");
        var third = new Profile(Guid.NewGuid(), "Third");
        test.Profiles.AddRange([next, third]);
        var full = Parse("""{"ordinaryUsageAllowed":false,"rateLimits":{"primary":{"usedPercent":100}}}""");
        var ok = Parse("""{"rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":10,"windowDurationMins":300},"secondary":{"usedPercent":90}}}}""");
        var other = ok with { Email = "two@example.org" };
        Dictionary<Guid, Usage> readings = new() { [Guid.Empty] = full, [next.Id] = ok, [third.Id] = other };
        Profile? Pick() => Selection.Next(test, Profile.Main, readings);
        if (Pick()!=third || ok.Windows?[0].Remaining!="90%" || ok.Windows[0].Label!="5 ч") return 2;
        if (Parse("""{"rateLimits":{"primary":{"usedPercent":100}}}""").State != State.Unknown) return 3;
        if (Parse("""{"rateLimits":{"rateLimitReachedType":"rate_limit_reached"}}""").State != State.Exhausted) return 4;
        if (Parse("""{"ordinaryUsageAllowed":false,"rateLimits":{"primary":{"usedPercent":1}}}""").State != State.Unknown) return 5;
        test.Automatic=false;
        if (Pick()!=null) return 6;
        test.Automatic=true;
        readings[third.Id]=new(State.Unknown);
        if (Pick()!=null) return 7;
        readings[third.Id]=other;
        readings[Guid.Empty]=ok;
        if (Pick()!=null) return 8;
        if (next.Home == Profile.Main.Home || next.Data == third.Data) return 9;
        var enrolled = next with { SharedHistory = true };
        var shared = Desktop.EnvironmentFor("ChatGPT.exe",enrolled);
        if (shared.Environment["CODEX_HOME"] != next.Home ||
            shared.Environment["CODEX_SQLITE_HOME"] != Profile.Main.Home ||
            shared.Environment["CODEX_ELECTRON_USER_DATA_PATH"] != next.Data) return 11;
        if (Desktop.EnvironmentFor("ChatGPT.exe",third).Environment.ContainsKey("CODEX_SQLITE_HOME") ||
            Desktop.EnvironmentFor("codex.exe",enrolled).Environment["CODEX_SQLITE_HOME"] != Profile.Main.Home) return 12;
        if (Parse("""{"rateLimits":{"primary":{"usedPercent":10},"secondary":{"usedPercent":100},"rateLimitReachedType":"workspace_member_usage_limit_reached"}}""").State != State.Unknown) return 10;
        var legacy = ProjectSidebar.Check();
        if (legacy != 0) return legacy;
        var sync = SyncChecks.Run();
        return sync == 0 ? CheckPanel() : sync;
    }
    public static async Task<int> Integration()
    {
        try
        {
            var desktop = await Desktop.Find();
            var profiles = Settings.Load().Profiles;
            foreach (var p in profiles) ProjectSidebar.Validate(p);
            Console.Error.WriteLine($"Shared additional profiles: {profiles.Count(p => p.SharedHistory && !p.Default)}");
            var ids = await desktop.Windows(profiles);
            if (!ids.ContainsKey(Guid.Empty)) return 21;
            var results = await Task.WhenAll(profiles.Select(async (p, i) =>
            {
                var watch = Stopwatch.StartNew();
                long? accountMs = null;
                var result = await Reader.Read(desktop.Cli, p, default, _ => accountMs = watch.ElapsedMilliseconds);
                Console.Error.WriteLine($"Profile {i+1}: window={ids.ContainsKey(p.Id)}, accountMs={accountMs}, totalMs={watch.ElapsedMilliseconds}, state={result.State}, quotas={result.Windows?.Length}");
                return result;
            }));
            Console.Error.WriteLine($"Distinct sign-ins: {results.Select(r=>r.Email).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count()}");
            var usage = results[0];
            Console.Error.WriteLine(usage.State + " " + usage.Error); return usage.State switch {
                State.SignIn => 22, State.Unknown when usage.Email == null => 23,
                _ when usage.Windows?.Length > 0 => 0, _ => 24 };
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.ToString()); return 25; }
    }
}
