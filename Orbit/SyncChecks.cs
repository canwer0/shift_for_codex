using static Orbit.Sqlite;
namespace Orbit;

static class SyncChecks
{
    static void Init(string dir,string local)
    {
        Directory.CreateDirectory(dir);
        using var db = new Sqlite(Path.Combine(dir,LocalHistory.State),create:true);
        db.Exec($"""
            CREATE TABLE _sqlx_migrations(version,checksum);
            CREATE TABLE projects(id TEXT PRIMARY KEY,name,metadata,position,created_at_ms,updated_at_ms);
            INSERT INTO projects VALUES('{local}','test','test',0,1,1);
            CREATE TABLE project_roots(project_id,position,path,PRIMARY KEY(project_id,position));
            CREATE TABLE threads({LocalHistory.ThreadColumns.Replace("id,rollout_path","id TEXT PRIMARY KEY,rollout_path")});
            CREATE TABLE thread_sections(id PRIMARY KEY);
            CREATE TABLE thread_attachments(id PRIMARY KEY);
            CREATE TABLE thread_dynamic_tools(thread_id);
            CREATE TABLE thread_read_receipts(thread_id);
            CREATE TABLE thread_spawn_edges(child_thread_id);
            CREATE TABLE session_model_ids(session_id);
            """);
        using var hist = new Sqlite(Path.Combine(dir,LocalHistory.History),create:true);
        hist.Exec("""
            CREATE TABLE _sqlx_migrations(version,checksum);
            CREATE TABLE thread_history_projection_state(thread_id PRIMARY KEY,next_rollout_byte_offset,items_revision);
            CREATE TABLE thread_turns(thread_id,turn_id);
            CREATE TABLE thread_items(thread_id,item);
            CREATE TABLE thread_realtime_items(thread_id);
            """);
        using var meta = new Sqlite(Path.Combine(dir,LocalHistory.Metadata),create:true);
        meta.Exec("""
            CREATE TABLE turns(id INTEGER PRIMARY KEY,rollout,turn_id,position,final_agent_ordinal,UNIQUE(rollout,turn_id));
            CREATE TABLE facts(turn,ordinal,fact_index,item_id,payload,PRIMARY KEY(turn,ordinal,fact_index));
            """);
        using var ui = new Sqlite(Path.Combine(dir,LocalHistory.Sidebar),create:true);
        ui.Exec("""
            CREATE TABLE settings(scope,key,value,PRIMARY KEY(scope,key));
            INSERT INTO settings VALUES('global','local-projects','{"legacy":{}}');
            """);
        ui.Exec($"INSERT INTO settings VALUES('global','other','{local}'),('global','app-server-project-id-by-legacy-project-id-by-host',json_object({Quote("local:"+dir)},json_object('legacy','{local}')))");
    }

    public static int Run()
    {
        var root = Directory.CreateTempSubdirectory("Shift тест '").FullName;
        var a = Path.Combine(root,"a");
        var b = Path.Combine(root,"b");
        var id = Guid.NewGuid().ToString();
        var file = Path.Combine("sessions","2026","01","01","rollout-2026-01-01T10-30-00-"+id+".jsonl");
        string source = Path.Combine(a,file);
        string dest = Path.Combine(b,file);
        int Merge(bool initial = false) => LocalHistory.Merge(a,b,Path.Combine(root,"backup"),initial);
        try
        {
            Init(a,"one");
            Init(b,"two");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source+".zst","sample");
            using (var db = new Sqlite(Path.Combine(a,LocalHistory.State)))
                db.Exec($"INSERT INTO threads(id,rollout_path,project_id,updated_at_ms,archived,is_pinned) VALUES('{id}',{Quote(source)},'one',100,0,1)");
            using (var h = new Sqlite(Path.Combine(a,LocalHistory.History)))
                h.Exec($"INSERT INTO thread_items VALUES('{id}','test')");
            using (var ui = new Sqlite(Path.Combine(a,LocalHistory.Sidebar)))
                ui.Exec("""INSERT INTO settings VALUES('global','electron-main-window-bounds','{"x":-1100,"y":0,"width":900,"height":700}')""");
            WindowPosition.Seed(a,b);
            if (Merge(true)!=1 || Merge()!=0 || File.ReadAllText(dest+".zst")!="sample") return 51;
            using (var db = new Sqlite(Path.Combine(b,LocalHistory.State)))
                if (db.Query("SELECT id FROM projects").Count!=1 ||
                    db.Query($"SELECT id FROM threads WHERE project_id='two' AND rollout_path={Quote(dest)} AND is_pinned=1").Count!=1) return 52;
            using (var ui = new Sqlite(Path.Combine(b,LocalHistory.Sidebar)))
                if (ui.Query("SELECT key FROM settings WHERE key='other' AND value='two' OR key='electron-main-window-bounds' AND json_extract(value,'$.x')=-1100").Count!=2) return 53;
            using (var db = new Sqlite(Path.Combine(a,LocalHistory.State)))
                db.Exec("UPDATE threads SET project_id=NULL,is_pinned=0");
            if (Merge()!=0) return 54;
            using (var db = new Sqlite(Path.Combine(b,LocalHistory.State)))
                if (db.Query("SELECT id FROM threads WHERE project_id IS NULL AND is_pinned=0").Count!=1) return 55;
            using (var db = new Sqlite(Path.Combine(a,LocalHistory.State)))
                db.Exec("UPDATE threads SET updated_at_ms=200");
            File.AppendAllText(source+".zst","2");
            using (var h = new Sqlite(Path.Combine(b,LocalHistory.History)))
                h.Exec("CREATE TRIGGER fail BEFORE INSERT ON thread_items BEGIN SELECT RAISE(ABORT,'rollback test'); END;");
            try { Merge(); return 56; }
            catch (IOException e) when (e.Message.Contains("rollback test")) { }
            if (File.ReadAllText(dest+".zst")!="sample") return 57;
            using (var db = new Sqlite(Path.Combine(b,LocalHistory.State)))
                if (db.Query("SELECT id FROM threads WHERE updated_at_ms=100").Count!=1) return 58;
            using (var h = new Sqlite(Path.Combine(b,LocalHistory.History)))
                h.Exec("DROP TRIGGER fail");
            if (Merge()!=1 || File.ReadAllText(dest+".zst")!="sample2") return 59;
            using (var db = new Sqlite(Path.Combine(a,LocalHistory.State)))
                db.Exec("UPDATE threads SET updated_at_ms=300,rollout_path='../other'");
            try { Merge(); return 60; }
            catch (IOException e) when (e.Message.Contains("путь истории")) { }
            return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex); return 61; }
        finally { Directory.Delete(root,true); }
    }
}
