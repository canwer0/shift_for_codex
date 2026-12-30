using System.Text.Json.Nodes;
using static Orbit.Sqlite;

namespace Orbit;

static class SidebarSync
{
    const string Mapping = "app-server-project-id-by-legacy-project-id-by-host";
    const string Projects = "local-projects", Assignments = "thread-project-assignments",
        Hosts = "thread-project-membership-host-ids", Loose = "projectless-thread-ids";
    static readonly string[] Keys = [Projects,Mapping,Assignments,Hosts,Loose,
        "project-order","pinned-thread-ids","sidebar-project-thread-orders","project-appearances"];

    static JsonObject Load(Sqlite db, string schema)
    {
        var result = new JsonObject();
        foreach (var row in db.Query($"SELECT key,value FROM {schema}.settings WHERE scope='global' AND key IN ({string.Join(',',Keys.Select(Quote))})"))
            result[row[0]!] = JsonNode.Parse(row[1]!);
        if (result[Projects] is not JsonObject) throw new IOException("Неизвестный формат списка проектов Codex.");
        return result;
    }

    static JsonObject Object(JsonObject obj, string key) => (obj[key] ??= new JsonObject()).AsObject();
    static HashSet<string> Ids(JsonObject obj, string key) =>
        (obj[key]?.AsArray() ?? []).Select(x => x!.GetValue<string>()).ToHashSet();

    // Legacy project IDs survive a migration between installations. The new
    // app-server IDs, however, can differ even for identical project roots.
    internal static Dictionary<string,string> Merge(Sqlite db, string source, string target, bool initial)
    {
        var a = Load(db,"sui");
        var b = Load(db,"ui");
        var before = b.DeepClone();
        var from = Object(Object(a,Mapping),"local:"+source);
        var to = Object(Object(b,Mapping),"local:"+target);
        var existing = db.Query("SELECT id FROM main.projects").Select(x => x[0]!).ToHashSet();
        var incoming = db.Query("SELECT id FROM src.projects").Select(x => x[0]!).ToHashSet();
        Dictionary<string,string> map = [];
        foreach (var (key,node) in from)
        {
            var id = node!.GetValue<string>();
            if (!incoming.Contains(id)) continue;
            var dest = to[key]?.GetValue<string>();
            if (dest == null || !existing.Contains(dest)) dest = id;
            to[key] = dest;
            map[id] = dest;
        }

        foreach (var key in new[]{Projects,"sidebar-project-thread-orders","project-appearances"})
        {
            var dest = Object(b,key);
            foreach (var (id,value) in Object(a,key))
            {
                if (initial && dest.ContainsKey(id) && (key != Projects ||
                    (dest[id]?["updatedAt"]?.GetValue<long>() ?? 0) >= (value?["updatedAt"]?.GetValue<long>() ?? 0))) continue;
                dest[id] = value?.DeepClone();
            }
        }
        foreach (var key in new[]{"project-order","pinned-thread-ids"})
        {
            var ids = Ids(a,key);
            if (initial || key == "project-order") ids.UnionWith(Ids(b,key));
            b[key] = new JsonArray(ids.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        }
        var assigned = Object(b,Assignments);
        var hosts = Object(b,Hosts);
        var loose = Ids(b,Loose);
        var srcHosts = Object(a,Hosts);
        foreach (var (id,value) in Object(a,Assignments))
        {
            if (value?["projectKind"]?.GetValue<string>() != "local" ||
                srcHosts[id]?.GetValue<string>() is not (null or "local") ||
                hosts[id]?.GetValue<string>() is not (null or "local") ||
                !Object(b,Projects).ContainsKey(value["projectId"]!.GetValue<string>()) ||
                (initial && (assigned.ContainsKey(id) || loose.Contains(id)))) continue;
            assigned[id] = value.DeepClone();
            hosts[id] = "local";
            loose.Remove(id);
        }
        foreach (var id in Ids(a,Loose))
        {
            if (hosts[id]?.GetValue<string>() is not (null or "local") ||
                (initial && assigned.ContainsKey(id))) continue;
            assigned.Remove(id);
            hosts.Remove(id);
            loose.Add(id);
        }
        b[Loose] = new JsonArray(loose.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        foreach (var (key,value) in b)
        {
            if (JsonNode.DeepEquals(value,before[key])) continue;
            db.Exec($"INSERT OR REPLACE INTO ui.settings(scope,key,value) VALUES('global',{Quote(key)},{Quote(value!.ToJsonString())})");
        }
        return map;
    }

    internal static void RestoreLegacy(Sqlite db, string target)
    {
        var data = Load(db,"ui");
        var map = Object(Object(data,Mapping),"local:"+target);
        var hosts = Object(data,Hosts);
        foreach (var (id,v) in Object(data,Assignments))
        {
            if (v?["projectKind"]?.GetValue<string>() != "local" ||
                hosts[id]?.GetValue<string>() is not (null or "local") ||
                map[v["projectId"]!.GetValue<string>()]?.GetValue<string>() is not string project) continue;
            db.Exec($"""
                UPDATE main.threads SET project_id={Quote(project)}
                WHERE id={Quote(id)} AND project_id IS NULL AND EXISTS(SELECT 1 FROM main.projects WHERE id={Quote(project)})
                """);
        }
        foreach (var id in Ids(data,"pinned-thread-ids"))
            db.Exec($"UPDATE main.threads SET is_pinned=1 WHERE id={Quote(id)} AND is_pinned=0");
    }
}
