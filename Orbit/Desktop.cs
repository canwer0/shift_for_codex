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

    // Only match the main process of this Store package and Orbit's exact data path.
    public Task<Dictionary<Guid,int>> Windows(IEnumerable<Profile> profiles)
    {
        var items = profiles.ToArray();
        return Task.Run(() =>
        {
            var result = new Dictionary<Guid, int>();
            var name = Path.GetFileName(exe);
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
            dynamic service = locator.ConnectServer(".", @"root\cimv2");
            foreach (dynamic row in service.ExecQuery($"SELECT ProcessId, ExecutablePath, CommandLine FROM Win32_Process WHERE Name='{name}'"))
            {
                string? path = row.Properties_.Item("ExecutablePath").Value as string, cmd = row.Properties_.Item("CommandLine").Value as string;
                if (!string.Equals(path, exe, StringComparison.OrdinalIgnoreCase) || cmd == null || cmd.Contains("--type=")) continue;
                var p = items.FirstOrDefault(x => x.Default
                    ? !cmd.Contains("--user-data-dir", StringComparison.OrdinalIgnoreCase)
                    : cmd.Contains("--user-data-dir=" + x.Data + "\"", StringComparison.OrdinalIgnoreCase) ||
                      cmd.EndsWith("--user-data-dir=" + x.Data, StringComparison.OrdinalIgnoreCase));
                if (p != null) result[p.Id] = Convert.ToInt32(row.Properties_.Item("ProcessId").Value);
            }
            return result;
        });
    }

    nint Window(int id)
    {
        try
        {
            using var p = Process.GetProcessById(id);
            return string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase) ? p.MainWindowHandle : 0;
        }
        catch { return 0; }
    }
    public async Task<bool> Open(Profile profile, int existing = 0, int? expectedForeground = null, bool launch = true)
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
                await Task.Delay(250);
                handle = Window(p.Id);
                if (handle == 0 && existing != 0) handle = Window(existing);
                if (handle != 0) break;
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

