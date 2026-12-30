using System.Runtime.InteropServices;
namespace Orbit;

// WINDOWPLACEMENT uses workspace coordinates. Keep the structure in those
// coordinates throughout, including negative origins and top/left taskbars.
[StructLayout(LayoutKind.Sequential)]
internal struct WindowPosition
{
    int length, flags, show;
    int minX, minY, maxX, maxY;
    int left, top, right, bottom;

    [DllImport("user32.dll")] static extern bool GetWindowPlacement(nint h, ref WindowPosition pos);
    [DllImport("user32.dll")] static extern bool SetWindowPlacement(nint h, ref WindowPosition pos);
    [DllImport("user32.dll")] static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h, out int pid);

    internal static WindowPosition? Read(nint h)
    {
        if (h == 0) return null;
        var old = SetThreadDpiAwarenessContext(-4);
        try
        {
            var p = new WindowPosition { length = Marshal.SizeOf<WindowPosition>() };
            if (!GetWindowPlacement(h,ref p) || p.right <= p.left || p.bottom <= p.top) return null;
            p.show = p.show == 3 || (p.show == 2 && (p.flags & 2) != 0) ? 3 : 1;
            p.flags = 0;
            return p;
        }
        finally { if (old != 0) SetThreadDpiAwarenessContext(old); }
    }

    internal readonly bool SamePlace(WindowPosition other) => show == other.show &&
        left == other.left && top == other.top && right == other.right && bottom == other.bottom;

    internal readonly bool Apply(nint h, int expectedPid)
    {
        if (h == 0 || GetWindowThreadProcessId(h,out int pid) == 0 || pid != expectedPid) return false;
        if (Read(h) is { } current && SamePlace(current)) return true;
        var old = SetThreadDpiAwarenessContext(-4);
        try
        {
            var copy = this;
            return SetWindowPlacement(h,ref copy);
        }
        finally { if (old != 0) SetThreadDpiAwarenessContext(old); }
    }

    // Electron reads DIP bounds before showing the window. Seed that one
    // setting after a clean quit to avoid a flash on the wrong screen.
    internal static void Seed(string previous, string next)
    {
        var a = Path.Combine(previous,LocalHistory.Sidebar);
        var b = Path.Combine(next,LocalHistory.Sidebar);
        if (a == b || !File.Exists(a) || !File.Exists(b)) return;
        try
        {
            using var db = new Sqlite(b);
            db.Attach(a,"src");
            db.Exec("""
                INSERT OR REPLACE INTO settings(scope,key,value)
                SELECT scope,key,value FROM src.settings WHERE scope='global' AND key='electron-main-window-bounds'
                  AND json_type(value)='object' AND json_type(value,'$.x') IN ('integer','real')
                  AND json_type(value,'$.y') IN ('integer','real')
                  AND json_extract(value,'$.width')>0 AND json_extract(value,'$.height')>0;
                """);
        }
        catch (IOException) { /* Native placement still works on a new Electron schema. */ }
    }
}
