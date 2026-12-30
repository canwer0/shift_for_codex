using System.Runtime.InteropServices;

namespace Orbit;

sealed partial class Desktop(string exe)
{
    public string Cli => Path.Combine(Path.GetDirectoryName(exe)!, "resources", "codex.exe");
    public static async Task<Desktop> Find()
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add("(Get-AppxPackage -Name OpenAI.Codex | Select-Object -First 1).InstallLocation");
        using var command = Process.Start(info)!;
        using var deadline = new CancellationTokenSource(12000);
        var result = (await command.StandardOutput.ReadToEndAsync(deadline.Token)).Trim();
        if (Path.IsPathFullyQualified(result))
            foreach (var file in new[] { "ChatGPT.exe", "Codex.exe" })
            {
                var path = Path.Combine(result, "app", file);
                if (File.Exists(path)) return new Desktop(path);
            }
        throw new FileNotFoundException("Приложение Codex из Microsoft Store не найдено.");
    }

    public static ProcessStartInfo EnvironmentFor(string path, Profile p)
    {
        var info = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = p.Home };
        foreach (var name in info.Environment.Keys.Where(k => k.StartsWith("CODEX_", StringComparison.OrdinalIgnoreCase)
            || k is "OPENAI_API_KEY" or "OPENAI_BASE_URL" or "CHATGPT_API_KEY" or "PLUGIN_ROOT" or "PLUGIN_DATA").ToList())
            info.Environment.Remove(name);
        info.Environment["CODEX_HOME"] = p.Home;
        if (!p.Default && p.SharedHistory)
            info.Environment["CODEX_SQLITE_HOME"] = Profile.Main.Home;
        if (!p.Default) info.Environment["CODEX_ELECTRON_USER_DATA_PATH"] = p.Data;
        return info;
    }

    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool FlashWindow(nint hwnd, bool invert);

    public static int Foreground()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out int id);
        return id;
    }

    // A Store update can leave the previous build running for days.
    internal static bool MatchesPackage(string installed, string? running)
    {
        if (string.Equals(installed, running, StringComparison.OrdinalIgnoreCase)) return true;
        if (running == null) return false;
        const string pattern = @"^(?<root>.+\\WindowsApps\\)OpenAI\.Codex_\d+\.\d+\.\d+\.\d+_x64__2p2nqsd0c76g0\\app\\(?:ChatGPT|Codex)\.exe$";
        var a = System.Text.RegularExpressions.Regex.Match(installed, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var b = System.Text.RegularExpressions.Regex.Match(running, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return a.Success && b.Success && StringComparer.OrdinalIgnoreCase.Equals(a.Groups["root"].Value, b.Groups["root"].Value);
    }

    // Only match the main process of this Store package and Orbit's exact data path.
    public Task<Dictionary<Guid,int>> Windows(IEnumerable<Profile> profiles)
    {
        var items = profiles.ToArray();
        return Task.Run(() =>
        {
            var result = new Dictionary<Guid, int>();
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
            dynamic service = locator.ConnectServer(".", @"root\cimv2");
            foreach (dynamic row in service.ExecQuery("SELECT ProcessId, ExecutablePath, CommandLine FROM Win32_Process WHERE Name='ChatGPT.exe' OR Name='Codex.exe'"))
            {
                string? path = row.Properties_.Item("ExecutablePath").Value as string, cmd = row.Properties_.Item("CommandLine").Value as string;
                if (!MatchesPackage(exe, path) || cmd == null || cmd.Contains("--type=")) continue;
                var p = items.FirstOrDefault(x => x.Default
                    ? !cmd.Contains("--user-data-dir", StringComparison.OrdinalIgnoreCase)
                    : cmd.Contains("--user-data-dir=" + x.Data + "\"", StringComparison.OrdinalIgnoreCase) ||
                      cmd.EndsWith("--user-data-dir=" + x.Data, StringComparison.OrdinalIgnoreCase));
                if (p != null && !result.TryAdd(p.Id, Convert.ToInt32(row.Properties_.Item("ProcessId").Value)))
                    throw new IOException("Открыто несколько экземпляров одного профиля Codex. Закройте лишние окна через Ctrl+Q.");
            }
            return result;
        });
    }

    nint Window(int id)
    {
        try
        {
            using var p = Process.GetProcessById(id);
            return MatchesPackage(exe, p.MainModule?.FileName) ? p.MainWindowHandle : 0;
        }
        catch { return 0; }
    }
    public WindowPosition? Capture(int pid) => WindowPosition.Read(Window(pid));

    public async Task<bool> Open(Profile profile, int existing = 0, int? expectedForeground = null, bool launch = true,
        WindowPosition? placement = null)
    {
        var handle = existing == 0 ? 0 : ProfileWindows.Reveal(existing);
        if (handle != 0)
        {
            for (int i = 0; i < 40 && !ProfileWindows.IsWindowVisible(handle); i++) await Task.Delay(25);
            if (!ProfileWindows.IsWindowVisible(handle)) return false;
        }
        else handle = Window(existing);
        if (handle == 0)
        {
            if (!launch) return false;
            Directory.CreateDirectory(profile.Home);
            var info = EnvironmentFor(exe, profile);
            if (!profile.Default)
            {
                Directory.CreateDirectory(profile.Data);
                info.ArgumentList.Add("--user-data-dir=" + profile.Data);
            }
            using var p = Process.Start(info)!;
            for (int i = 0; i < 50; i++)
            {
                await Task.Delay(i < 12 ? 90 : 300);
                handle = Window(p.Id);
                if (handle == 0 && existing != 0) handle = Window(existing);
                if (handle != 0) break;
            }
            if (handle != 0 && placement is { } pos)
            {
                pos.Apply(handle,p.Id);
                // Chromium can run a second layout pass as its renderer loads.
                await Task.Delay(180);
                if (Window(p.Id) == handle && !IsIconic(handle)) pos.Apply(handle,p.Id);
            }
        }
        if (handle == 0) return false;
        var foreground = GetForegroundWindow();
        if (foreground == handle) return true;
        if (expectedForeground.HasValue && Foreground() != expectedForeground) return false;
        if (IsIconic(handle))
        {
            ShowWindowAsync(handle, 9);
            for (int i = 0; i < 20 && IsIconic(handle); i++) await Task.Delay(25);
        }
        if (SetForegroundWindow(handle)) return true;
        FlashWindow(handle, true);
        return false;
    }
}
