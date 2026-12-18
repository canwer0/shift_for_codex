using System.Runtime.InteropServices;

namespace Orbit;

// Chat history, the project catalogue and turns already live in the shared
// Codex store. The desktop separately keeps a per-installation sidebar index.
static class ProjectSidebar
{
    const string Keys = """
        'local-projects','app-server-project-id-by-legacy-project-id-by-host',
        'project-order','projectless-thread-ids','sidebar-project-thread-orders',
        'thread-project-assignments','pinned-thread-ids','thread-project-membership-host-ids',
        'project-appearances'
        """;

    static string Store(Profile profile) => Path.Combine(profile.Home, ".codex-global-state.sqlite");

    public static void Validate(Profile profile)
    {
        if (profile.Default || !profile.SharedHistory) return;
        foreach (var folder in new[] { "sessions", "archived_sessions" })
        {
            var link = new DirectoryInfo(Path.Combine(profile.Home, folder));
            if (!link.Exists || !StringComparer.OrdinalIgnoreCase.Equals(
                link.ResolveLinkTarget(true)?.FullName, Path.Combine(Profile.Main.Home, folder)))
                throw new IOException("Не найдена общая папка " + folder + ". Проверьте связь профилей.");
        }
    }

    // Called after normal exit and before starting the next desktop. In multi-
    // window mode never write another window's live settings database.
    public static void Transfer(Profile? previous, Profile next)
    {
        if (previous?.Id == next.Id) return;
        if (previous is { Default: false, SharedHistory: true })
        {
            Validate(previous);
            Copy(Store(previous), Store(Profile.Main));
        }
        if (!next.Default && next.SharedHistory) Copy(Store(Profile.Main), Store(next));
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_exec(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, nint callback, nint arg, nint error);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_close(nint db);

    internal static int Check()
    {
        var path = Path.Combine(Path.GetTempPath(), "Shift Тест '" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        string a = Path.Combine(path,"a.sqlite"), b = Path.Combine(path,"b.sqlite");
        static void Exec(string path,string query)
        {
            var code = sqlite3_open_v2(path,out var db,6,0);
            try
            {
                if (code != 0 || sqlite3_exec(db,query,0,0,0) != 0) throw new IOException("SQLite check failed.");
            }
            finally { if (db != 0) sqlite3_close(db); }
        }
        try
        {
            foreach (string f in new[]{a,b})
                Exec(f,"CREATE TABLE settings(scope TEXT,key TEXT,value TEXT,PRIMARY KEY(scope,key));" +
                       "INSERT INTO settings VALUES('global','local-projects','{}'),('global','other','private');");
            Exec(a,"UPDATE settings SET value='{1}' WHERE key='local-projects'; UPDATE settings SET value='source' WHERE key='other';");
            Copy(a,b);
            Exec(b,"CREATE TEMP TABLE guard(ok INT CHECK(ok=1)); INSERT INTO guard SELECT count(*) FROM settings WHERE value='{1}';" +
                   "INSERT INTO guard SELECT count(*) FROM settings WHERE value='private'; UPDATE settings SET value='{2}' WHERE key='local-projects';");
            Copy(b,a);
            Exec(a,"CREATE TEMP TABLE guard(ok INT CHECK(ok=1)); INSERT INTO guard SELECT count(*) FROM settings WHERE value='{2}';" +
                   "INSERT INTO guard SELECT count(*) FROM settings WHERE value='source';");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 13; }
        finally { File.Delete(a); File.Delete(b); Directory.Delete(path,false); }
    }

    static void Copy(string source, string target)
    {
        if (!File.Exists(source) || !File.Exists(target))
            throw new IOException("Не найдена база боковой панели Codex.");
        var uri = new Uri(source).AbsoluteUri.Replace("'", "''") + "?mode=ro";
        const int readWriteUri = 0x02 | 0x40; // no CREATE
        var result = sqlite3_open_v2(target, out var db, readWriteUri, 0);
        try
        {
            if (result == 0)
            {
                // Abort on a changed or incomplete schema. Do not mirror unrelated
                // settings (remote access, logins, device identity, feature flags).
                result = sqlite3_exec(db, $"""
                    PRAGMA busy_timeout=3500;
                    PRAGMA trusted_schema=OFF;
                    ATTACH DATABASE '{uri}' AS prior;
                    BEGIN;
                    CREATE TEMP TABLE guard (ok INTEGER CHECK(ok=1));
                    INSERT INTO guard SELECT count(*) FROM prior.settings
                       WHERE scope='global' AND key='local-projects' AND substr(trim(value),1,1)=char(123);
                    INSERT INTO guard SELECT count(*) FROM main.settings
                       WHERE scope='global' AND key='local-projects';
                    INSERT OR REPLACE INTO main.settings(scope,key,value)
                       SELECT scope,key,value FROM prior.settings WHERE scope='global' AND key IN ({Keys});
                    COMMIT;
                    """, 0, 0, 0);
            }
            if (result != 0) throw new IOException($"Не удалось обновить боковую панель (SQLite {result}).");
        }
        finally { if (db != 0) sqlite3_close(db); }
    }
}
