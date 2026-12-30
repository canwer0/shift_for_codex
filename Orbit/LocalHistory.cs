using System.Text.RegularExpressions;
using static Orbit.Sqlite;

namespace Orbit;

// Each account keeps its own CODEX_HOME, SQLite stores and credentials.
// Only run between desktop processes. Main is the rendezvous point, so a
// normal switch touches at most the outgoing and incoming replicas.
static class LocalHistory
{
    internal const string State = "state_5.sqlite", History = "thread_history_1.sqlite",
        Metadata = "turn_metadata_1.sqlite", Sidebar = ".codex-global-state.sqlite";
    const string Index = "session_index.jsonl";
    static readonly string[] Stores = [State, History, Metadata, Sidebar];
    internal static bool Participates(Profile p) => !p.Default && p.SyncLocal && !p.SharedHistory;

    public static void Validate(IEnumerable<Profile> profiles)
    {
        foreach (var p in profiles.Where(p => p.Default || Participates(p)))
        {
            foreach (var file in Stores)
                if (!File.Exists(Path.Combine(p.Home, file)))
                    throw new IOException($"«{p.Name}» — отсутствует {file}. Сначала откройте профиль без синхронизации.");
            using var state = new Sqlite(Path.Combine(p.Home,State), readOnly:true);
            using var history = new Sqlite(Path.Combine(p.Home,History), readOnly:true);
            if (state.Query("SELECT max(version) FROM _sqlx_migrations")[0][0] != "64" ||
                history.Query("SELECT max(version) FROM _sqlx_migrations")[0][0] != "11")
                throw new IOException($"«{p.Name}» — изменилась структура баз Codex. Отключите синхронизацию до обновления Shift.");
            foreach (var folder in new[] { "sessions", "archived_sessions" })
                if (new DirectoryInfo(Path.Combine(p.Home, folder)).LinkTarget != null)
                    throw new IOException($"«{p.Name}» — папка {folder} уже связана с другим профилем.");
        }
    }

    internal static void Verify(Profile[] profiles)
    {
        Validate(profiles);
        foreach (var p in profiles.Where(p => p.Default || Participates(p)))
        {
            using var db = new Sqlite(Path.Combine(p.Home,State), readOnly:true);
            var rows = db.Query("SELECT id,rollout_path FROM threads");
            foreach (var row in rows)
            {
                var relative = Rollout(p.Home,row[1]!,row[0]!);
                var path = Path.Combine(p.Home,relative);
                if (!File.Exists(path) && !File.Exists(path+".zst"))
                    throw new IOException("Не найден файл истории " + row[0]);
            }
            Console.Error.WriteLine($"Threads: {rows.Count}, projects: {db.Query("SELECT count(*) FROM projects")[0][0]}, initialized: {p.SyncReady}");
        }
    }

    public static void Transfer(Profile[] profiles, Profile? previous, Profile next, string backupRoot)
    {
        var peers = profiles.Where(Participates).ToArray();
        if (peers.Length == 0) return;
        Validate(profiles);
        var pending = peers.Where(p => !p.SyncReady).ToArray();
        if (pending.Length > 0)
        {
            foreach (var p in pending.Append(Profile.Main))
                Backup(p.Home, Path.Combine(backupRoot, p.Id.ToString("N")));
        }
        void Send(Profile a, Profile b, bool initial) =>
            Merge(a.Home, b.Home, Path.Combine(backupRoot, b.Id.ToString("N")), initial);
        if (previous != null && Participates(previous) && previous.SyncReady)
            Send(previous, Profile.Main, false);
        foreach (var p in pending) Send(p, Profile.Main, true);
        foreach (var p in pending) Send(Profile.Main, p, true);
        if (Participates(next) && next.SyncReady) Send(Profile.Main, next, false);
    }

    internal static void Backup(string home, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Stores)
        {
            using var db = new Sqlite(Path.Combine(home,file), readOnly: true);
            db.Exec($"VACUUM INTO {Quote(Path.Combine(dest,file))}");
        }
        if (File.Exists(Path.Combine(home, Index)))
            File.Copy(Path.Combine(home, Index), Path.Combine(dest, Index));
    }

    // Only read files under the expected dated directory. In recent builds
    // rollout_path often ends in .jsonl even when the file is .jsonl.zst.
    static string Rollout(string home, string path, string id)
    {
        var full = Path.GetFullPath(path.StartsWith(@"\\?\") ? path[4..] : path);
        // Earlier SharedHistory versions stored paths through a junction in
        // another profile. Resolve only the validated suffix under this home.
        var local = Path.GetRelativePath(home, full);
        if (local.StartsWith(@"..\") && home == Profile.Main.Home)
        {
            var old = Path.GetRelativePath(Path.Combine(Settings.Root,"Profiles"),full).Split('\\');
            if (old.Length > 3 && Guid.TryParseExact(old[0],"N",out _) && old[1]=="home" &&
                old[2] is "sessions" or "archived_sessions" &&
                StringComparer.OrdinalIgnoreCase.Equals(new DirectoryInfo(Path.Combine(Settings.Root,"Profiles",old[0],"home",old[2]))
                    .ResolveLinkTarget(true)?.FullName, Path.Combine(home,old[2])))
                local = Path.Combine(old[2..]);
        }
        if (!Guid.TryParseExact(id, "D", out _) ||
            !Regex.IsMatch(local, @"^(?:sessions\\\d{4}\\\d{2}\\\d{2}|archived_sessions)\\rollout-[0-9T\-]+-" + id + @"\.jsonl(?:\.zst)?$"))
            throw new IOException("Неизвестный путь истории беседы " + id);
        return local;
    }

    static void CheckPath(string home, string relative)
    {
        var path = home;
        foreach (var segment in relative.Split('\\'))
        {
            path = Path.Combine(path, segment);
            if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Синхронизация остановлена. Обнаружена ссылка внутри каталога истории.");
        }
    }

    static bool Prefix(string shorter, string longer)
    {
        using var a = File.OpenRead(shorter);
        using var b = File.OpenRead(longer);
        if (a.Length > b.Length) return false;
        byte[] left = new byte[131072], right = new byte[left.Length];
        int n;
        while ((n = a.Read(left)) != 0)
        {
            b.ReadExactly(right.AsSpan(0,n));
            if (!left.AsSpan(0,n).SequenceEqual(right.AsSpan(0,n))) return false;
        }
        return true;
    }

    // Keep originals until the transaction commits. For normal appends only
    // the most recent copy is needed during rollback. Preserve non-prefix
    // rewrites and the initial enrollment versions in the backup directory.
    sealed class FileBatch : IDisposable
    {
        readonly List<(string Target,string? Old,bool Keep)> changes = [];
        public bool Committed { get; set; }
        public void Copy(string from, string to, string backup, bool initial)
        {
            bool exists = File.Exists(to);
            bool append = exists && Prefix(to,from);
            if (exists && initial && !append)
                throw new IOException("Разные версии беседы " + Path.GetFileName(to) + ". Обе сохранены, перенос остановлен.");
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            string tmp = to + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool keep = initial || !append;
            string? old = exists ? keep ? backup : tmp + ".previous" : null;
            try
            {
                File.Copy(from, tmp);
                if (old != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                    File.Replace(tmp,to,old);
                }
                else File.Move(tmp,to);
                changes.Add((to,old,keep));
            }
            finally { File.Delete(tmp); }
        }
        public void Dispose()
        {
            foreach (var (target,old,keep) in changes)
                if (!Committed)
                {
                    if (old == null) File.Delete(target);
                    else File.Move(old,target,true);
                }
                else if (old != null && !keep) File.Delete(old);
        }
    }

    static void MergeIndex(string source, string target)
    {
        var a = Path.Combine(source,Index);
        var b = Path.Combine(target,Index);
        if (!File.Exists(a)) return;
        var entries = new Dictionary<string, (DateTimeOffset Stamp, string Line)>();
        bool changed = false;
        foreach (var path in new[]{b,a})
        {
            if (!File.Exists(path)) continue;
            foreach (var line in File.ReadLines(path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = JsonDocument.Parse(line);
                var id = doc.RootElement.GetProperty("id").GetString()!;
                var stamp = doc.RootElement.GetProperty("updated_at").GetDateTimeOffset();
                if (!entries.TryGetValue(id, out var item) || stamp > item.Stamp ||
                    (path == b && stamp == item.Stamp))
                {
                    entries[id] = (stamp,line);
                    if (path == a) changed = true;
                }
            }
        }
        if (!changed) return;
        string tmp = b + ".shift-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllLines(tmp, entries.Values.OrderBy(x => x.Stamp).Select(x => x.Line));
            File.Move(tmp, b, true);
        }
        finally { File.Delete(tmp); }
    }

    internal static int Merge(string source, string target, string backup, bool initial)
    {
        if (StringComparer.OrdinalIgnoreCase.Equals(source,target)) return 0;
        using var db = new Sqlite(Path.Combine(target,State));
        db.Attach(Path.Combine(source,State),"src");
        foreach (var (file,name) in new[]{(History,"hist"),(Metadata,"meta"),(Sidebar,"ui")})
        {
            db.Attach(Path.Combine(source,file),"s"+name);
            db.Attach(Path.Combine(target,file),name,true);
        }
        db.Exec("BEGIN;");
        // Fail closed on incompatible schema versions before copying files.
        foreach (var (schema,other) in new[]{("main","src"),("hist","shist")})
            if (db.Query($"""
                SELECT 1 WHERE EXISTS(SELECT version,checksum FROM {schema}._sqlx_migrations
                    EXCEPT SELECT version,checksum FROM {other}._sqlx_migrations)
                OR EXISTS(SELECT version,checksum FROM {other}._sqlx_migrations
                    EXCEPT SELECT version,checksum FROM {schema}._sqlx_migrations)
                """).Count != 0)
                throw new IOException("Версии баз Codex различаются. Обновите все профили перед синхронизацией.");

        var map = SidebarSync.Merge(db,source,target,initial);
        db.Exec("""
            CREATE TEMP TABLE ids(old TEXT PRIMARY KEY, dest TEXT UNIQUE);
            CREATE TEMP TABLE delta(id TEXT PRIMARY KEY, path TEXT);
            """);
        foreach (var (old,dest) in map)
            db.Exec($"INSERT INTO ids VALUES({Quote(old)},{Quote(dest)})");
        db.Exec("""
            INSERT INTO ids SELECT id,id FROM src.projects WHERE id NOT IN (SELECT old FROM ids);
            INSERT INTO main.projects(id,name,metadata,position,created_at_ms,updated_at_ms)
            SELECT i.dest,p.name,'{}',p.position,p.created_at_ms,p.updated_at_ms FROM src.projects p
            JOIN ids i ON i.old=p.id WHERE true
            ON CONFLICT(id) DO UPDATE SET name=excluded.name,position=excluded.position,
               updated_at_ms=excluded.updated_at_ms WHERE excluded.updated_at_ms>projects.updated_at_ms;
            INSERT INTO main.project_roots SELECT i.dest,r.position,r.path FROM src.project_roots r
            JOIN ids i ON i.old=r.project_id JOIN src.projects a ON a.id=i.old JOIN main.projects b ON b.id=i.dest
            WHERE a.updated_at_ms>=b.updated_at_ms
            ON CONFLICT(project_id,position) DO UPDATE SET path=excluded.path WHERE path<>excluded.path;
            INSERT OR IGNORE INTO main.thread_sections SELECT * FROM src.thread_sections;
            """);
        var rows = db.Query("""
            SELECT a.id,a.rollout_path,b.rollout_path
            FROM src.threads a LEFT JOIN main.threads b USING(id)
            LEFT JOIN shist.thread_history_projection_state x ON x.thread_id=a.id
            LEFT JOIN hist.thread_history_projection_state y ON y.thread_id=a.id
            WHERE b.id IS NULL OR coalesce(a.updated_at_ms,a.updated_at*1000)>coalesce(b.updated_at_ms,b.updated_at*1000)
               OR (a.updated_at_ms IS b.updated_at_ms AND
                   (a.archived<>b.archived OR x.next_rollout_byte_offset>coalesce(y.next_rollout_byte_offset,-1)
                    OR (x.next_rollout_byte_offset=y.next_rollout_byte_offset AND x.items_revision IS NOT y.items_revision)))
            """);
        var retire = new List<(string Path,string Backup)>();
        using var files = new FileBatch();
        foreach (var row in rows)
        {
            var id = row[0]!;
            var relative = Rollout(source,row[1]!,id);
            var physical = relative;
            if (!File.Exists(Path.Combine(source,relative)) && !relative.EndsWith(".zst")) physical += ".zst";
            CheckPath(source,physical);
            CheckPath(target,physical);
            var to = Path.Combine(target, physical);
            if (row[2] is string old)
            {
                var oldPath = Rollout(target,old,id);
                if (!File.Exists(Path.Combine(target,oldPath)) && !oldPath.EndsWith(".zst")) oldPath += ".zst";
                CheckPath(target,oldPath);
                if (oldPath != physical && File.Exists(Path.Combine(target,oldPath)))
                    retire.Add((Path.Combine(target,oldPath),Path.Combine(backup,oldPath)));
            }
            files.Copy(Path.Combine(source,physical),to,Path.Combine(backup,physical),initial);
            db.Exec($"INSERT INTO delta VALUES({Quote(id)},{Quote(Path.Combine(target,relative))})");
        }
        CopyThreads(db, initial);
        if (initial) SidebarSync.RestoreLegacy(db,target);
        if (db.Query("PRAGMA main.foreign_key_check").Count != 0 || db.Query("PRAGMA meta.foreign_key_check").Count != 0)
            throw new IOException("Нарушена целостность базы истории. Обновление отменено.");
        db.Exec("COMMIT");
        files.Committed = true;
        foreach (var (path, saved) in retire)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
            File.Move(path,saved);
        }
        MergeIndex(source,target);
        return rows.Count;
    }

    static void CopyThreads(Sqlite db, bool initial)
    {
        // Never replace an existing thread row (REPLACE cascades to children).
        var columns = ThreadColumns.Split(',');
        if (!columns.SequenceEqual(db.Query("PRAGMA main.table_info(threads)").Select(r => r[1])))
            throw new IOException("Неизвестная структура таблицы чатов Codex.");
        var values = columns.Select(c => c switch {
            "rollout_path" => "d.path", "project_id" => "i.dest", _ => "a." + c });
        var updates = columns.Where(c => c is not ("id" or "approval_mode" or "sandbox_policy" or "creator_user_id" or "creator_account_id"))
            .Select(c => c+"=excluded."+c);
        db.Exec($"""
            INSERT INTO main.threads({string.Join(",",columns)})
            SELECT {string.Join(",",values)} FROM delta d JOIN src.threads a ON a.id=d.id
            LEFT JOIN ids i ON i.old=a.project_id WHERE true
            ON CONFLICT(id) DO UPDATE SET {string.Join(",",updates)};
            """);
        // Project moves, pins and renames do not always change the last turn.
        var predicate = initial ? "AND b.project_id IS NULL AND i.dest IS NOT NULL" : "";
        db.Exec($"""
            UPDATE main.threads AS b SET project_id=i.dest
            FROM src.threads a LEFT JOIN ids i ON i.old=a.project_id
            WHERE b.id=a.id AND b.project_id IS NOT i.dest AND a.updated_at_ms>=b.updated_at_ms {predicate};
            """);
        if (!initial)
            db.Exec("""
                UPDATE main.threads AS b SET is_pinned=a.is_pinned, name=a.name, title=a.title,
                    thread_section_id=a.thread_section_id,section_position=a.section_position,section_entered_at_ms=a.section_entered_at_ms
                FROM src.threads a WHERE b.id=a.id AND a.updated_at_ms>=b.updated_at_ms
                AND (a.is_pinned IS NOT b.is_pinned OR a.name IS NOT b.name OR a.title IS NOT b.title OR
                  a.thread_section_id IS NOT b.thread_section_id OR a.section_position IS NOT b.section_position);
                """);
        foreach (var table in new[]{"thread_dynamic_tools","thread_read_receipts"})
            db.Exec($"INSERT OR REPLACE INTO main.{table} SELECT * FROM src.{table} WHERE thread_id IN (SELECT id FROM delta)");
        db.Exec("""
            INSERT OR IGNORE INTO main.thread_attachments SELECT * FROM src.thread_attachments;
            INSERT OR REPLACE INTO main.thread_spawn_edges SELECT * FROM src.thread_spawn_edges WHERE child_thread_id IN (SELECT id FROM delta);
            INSERT OR IGNORE INTO main.session_model_ids SELECT * FROM src.session_model_ids WHERE session_id IN (SELECT id FROM delta);
            """);
        foreach (var table in new[]{"thread_history_projection_state","thread_turns","thread_items","thread_realtime_items"})
            db.Exec($"""
                DELETE FROM hist.{table} WHERE thread_id IN (SELECT id FROM delta);
                INSERT INTO hist.{table} SELECT * FROM shist.{table} WHERE thread_id IN (SELECT id FROM delta);
                """);
        // turn_metadata rowids are local. Resolve each fact by (rollout,
        // turn_id), including metadata found in only one replica at enrollment.
        var scope = initial ? "SELECT id FROM src.threads" : "SELECT id FROM delta";
        db.Exec($"""
            CREATE TEMP TABLE changed_turns AS
            SELECT a.id FROM smeta.turns a LEFT JOIN meta.turns b USING(rollout,turn_id)
            WHERE a.rollout IN ({scope}) AND (b.id IS NULL OR a.rollout IN (SELECT id FROM delta));
            INSERT INTO meta.turns(rollout,turn_id,position,final_agent_ordinal)
                SELECT rollout,turn_id,position,final_agent_ordinal FROM smeta.turns WHERE id IN (SELECT id FROM changed_turns)
                ON CONFLICT(rollout,turn_id) DO UPDATE SET position=excluded.position,final_agent_ordinal=excluded.final_agent_ordinal;
            INSERT OR REPLACE INTO meta.facts(turn,ordinal,fact_index,item_id,payload)
                SELECT b.id,f.ordinal,f.fact_index,f.item_id,f.payload FROM changed_turns d
                JOIN smeta.turns a ON a.id=d.id JOIN meta.turns b USING(rollout,turn_id)
                JOIN smeta.facts f ON f.turn=a.id;
            """);
    }

    internal const string ThreadColumns =
        "id,rollout_path,created_at,updated_at,source,model_provider,cwd,title,sandbox_policy,approval_mode," +
        "tokens_used,has_user_event,archived,archived_at,git_sha,git_branch,git_origin_url,cli_version,first_user_message," +
        "agent_nickname,agent_role,memory_mode,model,reasoning_effort,agent_path,created_at_ms,updated_at_ms,thread_source," +
        "preview,recency_at,recency_at_ms,history_mode,name,is_pinned,thread_section_id,section_position,section_entered_at_ms," +
        "project_id,originator,daybreak_enabled,creator_user_id,creator_account_id,attached_thread_parent_id";
}
