using System.Text;
using System.Runtime.InteropServices;

namespace Orbit;

// A window property survives an Orbit restart but is discarded by Windows
// when the window closes. Never unhide a window hidden by Codex itself.
internal static class ProfileWindows
{
    const string Mark = "Orbit.HiddenProfile.v1";
    const int Hide = 0, ShowNoActivate = 8, Owner = 4;
    delegate bool Callback(nint handle, nint data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback callback, nint data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32.dll")] static extern nint GetWindow(nint h, int code);
    [DllImport("user32.dll")] static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint h, int cmd);
    [DllImport("user32.dll",CharSet = CharSet.Unicode)] static extern int GetClassName(nint h, StringBuilder name, int size);
    [DllImport("user32.dll",CharSet = CharSet.Unicode)] static extern bool SetProp(nint h, string key, nint value);
    [DllImport("user32.dll",CharSet = CharSet.Unicode)] static extern nint GetProp(nint h, string key);
    [DllImport("user32.dll",CharSet = CharSet.Unicode)] static extern nint RemoveProp(nint h, string key);

    readonly record struct Entry(nint Handle, int Pid, bool Tagged);
    static List<Entry> Collect(IReadOnlyDictionary<Guid,int>? ids = null)
    {
        var result = new List<Entry>();
        EnumWindows((h,_) =>
        {
            GetWindowThreadProcessId(h, out int pid);
            if (pid == 0 || GetWindow(h, Owner) != 0) return true;
            bool tagged = GetProp(h, Mark) == pid;
            if (!tagged && (ids == null || !ids.Values.Contains(pid) || !IsWindowVisible(h))) return true;
            var name = new StringBuilder(64);
            GetClassName(h, name, name.Capacity);
            if (name.ToString() == "Chrome_WidgetWin_1") result.Add(new(h, pid, tagged));
            return true;
        }, 0);
        return result;
    }
    static void Restore(Entry entry)
    {
        if (!entry.Tagged) return;
        if (ShowWindowAsync(entry.Handle, ShowNoActivate)) RemoveProp(entry.Handle, Mark);
    }
    public static bool IsTagged(int pid) => Collect().Any(x => x.Pid == pid && x.Tagged);
    public static void RestoreAll()
    {
        foreach (var entry in Collect()) Restore(entry);
    }
    public static nint Reveal(int pid)
    {
        var hidden = Collect().Where(x => x.Pid == pid).ToList();
        foreach (var entry in hidden) Restore(entry);
        return hidden.FirstOrDefault().Handle;
    }

    // EnumWindows supplies desktop Z order. Keep the top non-minimized
    // profile when Orbit itself is in the foreground on first launch.
    public static Guid? Arrange(IReadOnlyDictionary<Guid,int> ids, Guid? preferred)
    {
        var entries = Collect(ids);
        var visible = entries.Where(x => ids.Values.Contains(x.Pid) && IsWindowVisible(x.Handle))
                             .OrderBy(x => IsIconic(x.Handle)).ToList();
        int keep = preferred.HasValue ? ids.GetValueOrDefault(preferred.Value) : 0;
        if (visible.All(x => x.Pid != keep)) keep = visible.FirstOrDefault().Pid;
        if (keep == 0) return null;
        foreach (var entry in entries)
        {
            if (entry.Pid == keep || !ids.Values.Contains(entry.Pid)) Restore(entry);
            else if (IsWindowVisible(entry.Handle) && SetProp(entry.Handle, Mark, entry.Pid))
            {
                if (!ShowWindowAsync(entry.Handle, Hide)) RemoveProp(entry.Handle, Mark);
            }
        }
        return ids.First(kv => kv.Value == keep).Key;
    }
}
