global using System;
global using System.IO;
global using System.Linq;
global using System.Collections.Generic;
global using System.Threading;
global using System.Threading.Tasks;
global using System.Diagnostics;
global using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orbit;

record Profile(Guid Id, string Name)
{
    // Only enrolled profiles use the primary Codex data store. Authentication
    // and the desktop's browser session still belong to the individual profile.
    public bool SharedHistory { get; init; }
    public bool SyncLocal { get; init; }
    public bool SyncReady { get; init; }
    public static readonly Profile Main = new(Guid.Empty, "Основной");
    [JsonIgnore] public bool Default => Id == Guid.Empty;
    [JsonIgnore] public string Directory => Path.Combine(Settings.Root, "Profiles", Id.ToString("N"));
    [JsonIgnore] public string Data => Path.Combine(Directory, "desktop");
    public DateTime SessionStamp() => File.GetLastWriteTimeUtc(Path.Combine(Home, "auth.json"));
    [JsonIgnore] public string Home => Default
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex")
        : Path.Combine(Directory, "home");
}

class Settings
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexOrbit");
    static string FileName => Path.Combine(Root, "settings.json");
    public List<Profile> Profiles { get; set; } = [Profile.Main];
    public bool Automatic { get; set; } = true;
    public bool SingleInstance { get; set; } = true;
    public bool DarkTheme { get; set; }
    public Guid? LastSharedProfile { get; set; }
    public static Settings Load()
    {
        if (!File.Exists(FileName)) return new();
        var data = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FileName));
        if (data?.Profiles is not { Count: > 0 } profiles || !profiles[0].Default ||
            profiles.Select(x => x.Id).Distinct().Count() != profiles.Count)
            throw new InvalidDataException("Проверьте список профилей в " + FileName);
        return data;
    }
    public void Save()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(FileName + ".new", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(FileName + ".new", FileName, true);
    }
}

enum State { Checking, SignIn, Available, Exhausted, Unknown, Other }
record Quota(int Used, int? Minutes, long? Reset)
{
    public string Label => Minutes switch {
        10080 => "Неделя", 1440 => "Сутки", null => "Лимит",
        int m when m % 60 == 0 => $"{m / 60} ч", _ => $"{Minutes} мин"
    };
    public string Remaining => $"{100 - Used}%";
    public string When => Reset is > 0 and < 253402300799
        ? DateTimeOffset.FromUnixTimeSeconds(Reset.Value).LocalDateTime.ToString("dd.MM, HH:mm") : "—";
}
record Usage(State State, string? Email = null, string? Plan = null, Quota[]? Windows = null, string? Error = null)
{
    public string Description => State switch {
        State.Checking when Email != null => "Вход выполнен · проверяю лимиты…",
        State.Checking => "Проверка…", State.SignIn => "Нужен вход", State.Available => "Доступен",
        State.Exhausted => "Лимит исчерпан", State.Other => "Другой тип входа", _ => "Нет данных"
    };
    public static Usage Parse(JsonElement result, string? email, string? plan)
    {
        var bucket = result.Child("rateLimitsByLimitId").Child("codex");
        if (bucket.ValueKind != JsonValueKind.Object) bucket = result.Child("rateLimits");
        var windows = new List<Quota>();
        foreach (var key in new[] { "primary", "secondary" })
        {
            var window = bucket.Child(key);
            if (window.Number("usedPercent") is not (>= 0 and <= 100) ||
                window.Number("usedPercent") is not long used) continue;
            windows.Add(new((int)used, (int?)window.Number("windowDurationMins"), window.Number("resetsAt")));
        }
        var allowed = result.Child("ordinaryUsageAllowed").ValueKind;
        var reached = bucket.Text("rateLimitReachedType");
        var blocked = bucket.Child("spendControlReached").ValueKind == JsonValueKind.True;
        var full = windows.Any(w => w.Used >= 100);
        var limit = reached == "rate_limit_reached" || (allowed == JsonValueKind.False && full);
        // Never interpret missing permission, a reset timestamp or a rounded 100% as a confirmed limit.
        var state = blocked || reached is not (null or "rate_limit_reached") ? State.Unknown :
            limit && allowed != JsonValueKind.True ? State.Exhausted :
            allowed != JsonValueKind.False && !full && windows.Count > 0 && reached == null ? State.Available : State.Unknown;
        return new(state, email, plan, windows.ToArray(), state == State.Unknown ? "Проверьте использование в настройках Codex." : null);
    }
}
static class JsonAccess
{
    public static JsonElement Child(this JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var value) ? value : default;
    public static long? Number(this JsonElement el, string key) =>
        el.Child(key) is { ValueKind: JsonValueKind.Number } n && n.TryGetInt64(out var i) ? i : null;
    public static string? Text(this JsonElement el, string key) =>
        el.Child(key) is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;
}

static class Selection
{
    public static Profile? Next(Settings settings, Profile current, Dictionary<Guid, Usage> readings)
    {
        if (!settings.Automatic || !readings.TryGetValue(current.Id, out var source) ||
            source.State != State.Exhausted || string.IsNullOrWhiteSpace(source.Email)) return null;
        var list = settings.Profiles;
        int index = list.FindIndex(x => x.Id == current.Id);
        if (index < 0) return null;
        for (int i = 1; i < list.Count; i++)
        {
            var candidate = list[(index + i) % list.Count];
            if (readings.TryGetValue(candidate.Id, out var usage) && usage.State == State.Available &&
                !string.IsNullOrWhiteSpace(usage.Email) && !StringComparer.OrdinalIgnoreCase.Equals(source.Email, usage.Email))
                return candidate;
        }
        return null;
    }
}
