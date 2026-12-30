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

    internal static int Check()
    {
        var path = Path.Combine(Path.GetTempPath(), "Shift Тест '" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        string a = Path.Combine(path,"a.sqlite"), b = Path.Combine(path,"b.sqlite");
        static void Exec(string path,string query)
        {
            using var db = new Sqlite(path,create:true);
            db.Exec(query);
        }
        try
        {
            foreach (string f in new[]{a,b})
                Exec(f,"CREATE TABLE settings(scope TEXT,key TEXT,value TEXT,PRIMARY KEY(scope,key));" +
                       "INSERT INTO settings VALUES('global','local-projects','{}'),('global','other','private');");
            Exec(a,"""
                UPDATE settings SET value='{"p":{}}' WHERE key='local-projects';
                UPDATE settings SET value='source' WHERE key='other';
                INSERT INTO settings VALUES
                    ('global','thread-project-assignments','{"new":{"projectKind":"local","projectId":"p"}}'),
                    ('global','thread-project-membership-host-ids','{"new":"local"}'),
                    ('global','projectless-thread-ids','["removed"]');
                """);
            Exec(b,"""
                INSERT INTO settings VALUES
                    ('global','thread-project-assignments','{"old":{"projectKind":"local","projectId":"p"},"removed":{"projectKind":"local","projectId":"p"},"remote":{"projectKind":"local","projectId":"p"}}'),
                    ('global','thread-project-membership-host-ids','{"old":"local","removed":"local","remote":"remote"}');
                """);
            Copy(a,b);
            Exec(b,"""
                CREATE TEMP TABLE guard(ok INT CHECK(ok=1));
                INSERT INTO guard SELECT count(*) FROM settings WHERE value='{"p":{}}';
                INSERT INTO guard SELECT count(*) FROM settings WHERE value='private';
                INSERT INTO guard SELECT count(*) FROM settings WHERE key='thread-project-assignments'
                   AND json_extract(value,'$.old.projectId')='p' AND json_extract(value,'$.new.projectId')='p'
                   AND json_type(value,'$.removed') IS NULL AND json_type(value,'$.remote') IS NULL;
                INSERT INTO guard SELECT count(*) FROM settings WHERE key='thread-project-membership-host-ids'
                   AND json_extract(value,'$.old')='local';
                UPDATE settings SET value='{"q":{}}' WHERE key='local-projects';
                """);
            Copy(b,a);
            Exec(a,"CREATE TEMP TABLE guard(ok INT CHECK(ok=1)); INSERT INTO guard SELECT count(*) FROM settings WHERE value='{\"q\":{}}';" +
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
        using var db = new Sqlite(target);
        db.Attach(source,"prior");
        db.Exec($"""
            BEGIN;
            CREATE TEMP TABLE guard (ok INTEGER CHECK(ok=1));
            INSERT INTO guard SELECT count(*) FROM prior.settings
               WHERE scope='global' AND key='local-projects' AND json_type(value)='object';
            INSERT INTO guard SELECT count(*) FROM main.settings
               WHERE scope='global' AND key='local-projects';
            -- Keep local assignments created while the source window was stale.
            -- Explicit moves, removals and deleted projects take precedence.
            CREATE TEMP TABLE missing AS
            WITH incoming AS (SELECT key, value FROM prior.settings WHERE scope='global'),
                 existing AS (SELECT key, value FROM main.settings WHERE scope='global')
            SELECT a.key AS id, a.value AS assignment
            FROM json_each((SELECT value FROM existing WHERE key='thread-project-assignments')) a
            JOIN json_each((SELECT value FROM existing WHERE key='thread-project-membership-host-ids')) h
              ON h.key=a.key AND h.value='local'
            WHERE json_extract(a.value,'$.projectKind')='local'
              AND json_extract(a.value,'$.projectId') IN
                (SELECT key FROM json_each((SELECT value FROM incoming WHERE key='local-projects')))
              AND NOT EXISTS (SELECT 1 FROM json_each((SELECT value FROM incoming WHERE key='thread-project-assignments')) t WHERE t.key=a.key)
              AND NOT EXISTS (SELECT 1 FROM json_each((SELECT value FROM incoming WHERE key='projectless-thread-ids')) t WHERE t.value=a.key)
              AND NOT EXISTS (SELECT 1 FROM json_each((SELECT value FROM incoming WHERE key='thread-project-membership-host-ids')) t WHERE t.key=a.key AND t.value<>'local');
            INSERT OR REPLACE INTO main.settings(scope,key,value)
               SELECT scope,key,value FROM prior.settings WHERE scope='global' AND key IN ({Keys});
            UPDATE main.settings SET value=json_patch(value,
               (SELECT json_group_object(id,json(assignment)) FROM missing))
               WHERE scope='global' AND key='thread-project-assignments' AND EXISTS (SELECT 1 FROM missing);
            UPDATE main.settings SET value=json_patch(value,
               (SELECT json_group_object(id,'local') FROM missing))
               WHERE scope='global' AND key='thread-project-membership-host-ids' AND EXISTS (SELECT 1 FROM missing);
            COMMIT;
            """);
    }
}
