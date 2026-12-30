using System.Runtime.InteropServices;
using System.Text;
namespace Orbit;

sealed partial class Desktop
{
    // Win64 INPUT union: 8-byte header followed by 32 bytes of input data.
    [StructLayout(LayoutKind.Explicit,Size=40)]
    struct KeyInput
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public ushort key;
        [FieldOffset(12)] public uint flags;
        public KeyInput(ushort key, bool up = false)
        {
            type = 1;
            this.key = key;
            flags = up ? 2u : 0u;
        }
    }
    [DllImport("user32.dll")] static extern uint SendInput(uint count, KeyInput[] inputs, int size);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint h);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(nint h, StringBuilder b, int n);

    // Only request a normal Quit. Never force-terminate the desktop or
    // dismiss its confirmation dialogs. The caller must await actual exit.
    public async Task<bool> QuitProfile(Profile profile, int id, CancellationToken ct, int? expected = null)
    {
        if (id <= 0 || (await Windows([profile])).GetValueOrDefault(profile.Id) != id) return false;
        using var process = Process.GetProcessById(id);
        if (process.HasExited) return true;
        if (expected.HasValue && (expected.Value != id || Foreground() != id)) return false;
        if (Window(id) == 0 && !ProfileWindows.IsTagged(id)) return false;
        if (!await Open(profile, id, launch: false)) return false;
        var hwnd = Window(id);
        var className = new StringBuilder(64);
        if (hwnd == 0 || GetClassName(hwnd, className, 64) == 0 || className.ToString() != "Chrome_WidgetWin_1") return false;
        for (int i=0; i<20 && GetForegroundWindow()!=hwnd; i++) await Task.Delay(40,ct);
        await Task.Delay(150,ct);
        KeyInput[] quit = [new(0x11), new(0x51), new(0x51,true), new(0x11,true)];
        ct.ThrowIfCancellationRequested();
        if (process.HasExited) return true;
        if (new[]{1,2,16,17,18,81,91,92}.Any(k => GetAsyncKeyState(k)<0) ||
            !IsWindowEnabled(hwnd) || Foreground()!=id || GetForegroundWindow()!=hwnd) return false;
        if (SendInput(4, quit, Marshal.SizeOf<KeyInput>()) != 4) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(14));
        try { await process.WaitForExitAsync(timeout.Token); return true; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return process.HasExited; }
    }

    public async Task<bool> LeaveOnly(IReadOnlyList<Profile> profiles, Guid keep, CancellationToken ct,
        bool hiddenOnly = false, int? expected = null, Dictionary<Guid,int>? snapshot = null)
    {
        if (!profiles.Any(p => p.Id == keep)) return false;
        var ids = snapshot ?? await Windows(profiles);
        if (hiddenOnly && !ids.ContainsKey(keep)) return false;
        foreach (var other in profiles.Where(p => p.Id != keep && ids.ContainsKey(p.Id)))
        {
            ct.ThrowIfCancellationRequested();
            int pid = ids[other.Id];
            if (hiddenOnly && (other.Default || !ProfileWindows.IsTagged(pid))) return false;
            if (!await QuitProfile(other, pid, ct, expected)) return false;
        }
        var remaining = await Windows(profiles);
        if (snapshot != null)
        {
            snapshot.Clear();
            foreach (var pair in remaining) snapshot.Add(pair.Key,pair.Value);
        }
        return remaining.Keys.All(key => key == keep);
    }
}
