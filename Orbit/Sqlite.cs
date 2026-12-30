using System.Runtime.InteropServices;

namespace Orbit;

// Use the SQLite shipped with Windows. Open existing stores only, never
// create an empty store at a mistyped path or attach a writable source.
internal sealed class Sqlite : IDisposable
{
    const string Library = "winsqlite3.dll";
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_exec(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, Row? callback, nint arg, nint error);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern nint sqlite3_errmsg(nint db);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_close(nint db);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int Row(nint arg, int count, nint values, nint names);
    nint handle;

    public Sqlite(string path, bool create = false, bool readOnly = false)
    {
        int code = sqlite3_open_v2(path, out handle, 64 | (readOnly ? 1 : create ? 6 : 2), 0);
        try
        {
            Check(code);
            Exec("PRAGMA busy_timeout=3500; PRAGMA trusted_schema=OFF; PRAGMA foreign_keys=ON;");
        }
        catch { Dispose(); throw; }
    }

    void Check(int code)
    {
        if (code != 0)
            throw new IOException($"SQLite {code} — " + (handle == 0 ? "база недоступна" :
                Marshal.PtrToStringUTF8(sqlite3_errmsg(handle))));
    }
    public static string Quote(string s) => "'" + s.Replace("'", "''") + "'";
    public void Attach(string path, string alias, bool writable = false)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Не найдена база " + Path.GetFileName(path));
        var uri = new Uri(path).AbsoluteUri + (writable ? "?mode=rw" : "?mode=ro");
        Exec($"ATTACH DATABASE {Quote(uri)} AS {alias}");
    }
    public void Exec(string sql) => Check(sqlite3_exec(handle, sql, null, 0, 0));
    public List<string?[]> Query(string sql)
    {
        var rows = new List<string?[]>();
        int Read(nint arg, int count, nint values, nint names)
        {
            var row = new string?[count];
            for (int i = 0; i < count; i++)
                row[i] = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(values, i * IntPtr.Size));
            rows.Add(row);
            return 0;
        }
        Check(sqlite3_exec(handle, sql, Read, 0, 0));
        return rows;
    }
    public void Dispose()
    {
        if (handle != 0) sqlite3_close(handle);
        handle = 0;
    }
}
