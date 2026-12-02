using System.Text.Json.Serialization;
using System.Text.Json;
using Google.Protobuf.Reflection;
using ScTelemetrie.Core.Protocol;

namespace ScTelemetrie.Core.Schema;

// New build → detect automatically what is new compared to the previous build of the same channel.

/// <summary>A field that is new, removed or changed. <see cref="OldType"/> only for changes.</summary>
public sealed record FieldChange(string Path, string Type, bool IsMessage, string? OldType = null);

/// <summary>Enum with new and/or removed values (completely new enums: all values under Added).</summary>
public sealed record EnumChange(string Name, List<string> Added, List<string> Removed, bool IsNew);

/// <summary>An action that is new, removed or changed. <see cref="OldHoldable"/> only for changes.</summary>
public sealed record ActionChange(string Name, string Category, bool Holdable, bool? OldHoldable = null, string? OldCategory = null);

public sealed class SchemaDiffResult
{
    public List<FieldChange> AddedFields { get; set; } = [];
    public List<FieldChange> RemovedFields { get; set; } = [];
    public List<FieldChange> ChangedFields { get; set; } = [];
    public List<string> AddedMethods { get; set; } = [];
    public List<string> RemovedMethods { get; set; } = [];
    public List<EnumChange> Enums { get; set; } = [];

    public bool IsEmpty => AddedFields.Count == 0 && RemovedFields.Count == 0 && ChangedFields.Count == 0
                           && AddedMethods.Count == 0 && RemovedMethods.Count == 0 && Enums.Count == 0;

    /// <summary>New fields with a value (no message nodes) – this is what the UI counts.</summary>
    public int AddedLeafCount => AddedFields.Count(f => !f.IsMessage);
}

public sealed class ActionDiffResult
{
    public List<ActionChange> Added { get; set; } = [];
    public List<ActionChange> Removed { get; set; } = [];
    public List<ActionChange> Changed { get; set; } = [];

    public bool IsEmpty => Added.Count == 0 && Removed.Count == 0 && Changed.Count == 0;
}

public static class SchemaDiff
{
    public static SchemaDiffResult Compare(TelemetrySchema old, TelemetrySchema current)
    {
        var r = new SchemaDiffResult();
        var a = old.Fields.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var b = current.Fields.ToDictionary(f => f.Path, StringComparer.Ordinal);

        foreach (var f in current.Fields)
        {
            if (!a.TryGetValue(f.Path, out var o)) r.AddedFields.Add(new FieldChange(f.Path, TypeOf(f), f.IsMessage));
            else if (TypeOf(o) != TypeOf(f)) r.ChangedFields.Add(new FieldChange(f.Path, TypeOf(f), f.IsMessage, TypeOf(o)));
        }
        foreach (var f in old.Fields)
            if (!b.ContainsKey(f.Path)) r.RemovedFields.Add(new FieldChange(f.Path, TypeOf(f), f.IsMessage));

        var ma = Methods(old);
        var mb = Methods(current);
        r.AddedMethods = mb.Where(m => !ma.Contains(m)).ToList();
        r.RemovedMethods = ma.Where(m => !mb.Contains(m)).ToList();

        var ea = Enums(old);
        var eb = Enums(current);
        foreach (var (name, values) in eb)
        {
            if (!ea.TryGetValue(name, out var before))
            {
                r.Enums.Add(new EnumChange(name, values.ToList(), [], IsNew: true));
                continue;
            }
            var added = values.Where(v => !before.Contains(v)).ToList();
            var removed = before.Where(v => !values.Contains(v)).ToList();
            if (added.Count > 0 || removed.Count > 0) r.Enums.Add(new EnumChange(name, added, removed, IsNew: false));
        }
        foreach (var (name, values) in ea)
            if (!eb.ContainsKey(name)) r.Enums.Add(new EnumChange(name, [], values.ToList(), IsNew: false));

        return r;
    }

    /// <summary>Type for the comparison, e.g. "float", "LocationName[]".</summary>
    public static string TypeOf(SchemaField f) => f.TypeName + (f.IsRepeated ? "[]" : "");

    private static List<string> Methods(TelemetrySchema s) =>
        s.Service?.Methods.Select(m => m.Name).ToList() ?? [];

    /// <summary>All enums of the package (short name → values in order).</summary>
    private static Dictionary<string, List<string>> Enums(TelemetrySchema s)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(EnumDescriptor e) => result[e.Name] = e.Values.Select(v => v.Name).ToList();
        void Walk(MessageDescriptor m)
        {
            foreach (var e in m.EnumTypes) Add(e);
            foreach (var n in m.NestedTypes) Walk(n);
        }
        foreach (var file in s.Files)
        {
            foreach (var e in file.EnumTypes) Add(e);
            foreach (var m in file.MessageTypes) Walk(m);
        }
        return result;
    }
}

public static class ActionDiff
{
    public static ActionDiffResult Compare(IReadOnlyList<TriggerableAction> old, IReadOnlyList<TriggerableAction> current)
    {
        var r = new ActionDiffResult();
        var a = old.GroupBy(x => x.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var b = current.GroupBy(x => x.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var x in b.Values.OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            if (!a.TryGetValue(x.Name, out var o)) r.Added.Add(new ActionChange(x.Name, x.Category, x.Holdable));
            else if (o.Holdable != x.Holdable || o.Category != x.Category)
                r.Changed.Add(new ActionChange(x.Name, x.Category, x.Holdable, o.Holdable, o.Category));
        }
        foreach (var o in a.Values.OrderBy(x => x.Name, StringComparer.Ordinal))
            if (!b.ContainsKey(o.Name)) r.Removed.Add(new ActionChange(o.Name, o.Category, o.Holdable));
        return r;
    }
}

/// <summary>
/// What a build has that is new compared to the previous build of the same channel.
/// Stored as changes\&lt;BuildKey&gt;.json next to the app.
/// </summary>
public sealed class BuildChanges
{
    public string BuildKey { get; set; } = "";
    public string Channel { get; set; } = "";
    public string ChangeNum { get; set; } = "";

    /// <summary>Base of the comparison; null = no previous build of this channel known (then nothing is new).</summary>
    public string? BaseBuildKey { get; set; }
    public string? BaseChangeNum { get; set; }

    public DateTime DetectedUtc { get; set; }

    /// <summary>"Mark as seen" – applies to all devices.</summary>
    public DateTime? SeenUtc { get; set; }

    public SchemaDiffResult Schema { get; set; } = new();

    /// <summary>null = action list of this build still unknown (the game has not been connected with this build yet).</summary>
    public ActionDiffResult? Actions { get; set; }

    /// <summary>The base build had no actions – all actions are new.</summary>
    public bool ActionsFirstTime { get; set; }

    /// <summary>Note on the action comparison, e.g. when the list of the base build is missing.</summary>
    public string? ActionsNote { get; set; }

    [JsonIgnore] public bool HasChanges => !Schema.IsEmpty || Actions is { IsEmpty: false };

    /// <summary>Short summary, e.g. "46 new fields, 3 new enums, 2 new actions".</summary>
    public string Summary()
    {
        var parts = new List<string>();
        void Add(int n, string what) { if (n > 0) parts.Add($"{n} {what}{(n == 1 ? "" : "s")}"); }
        Add(Schema.AddedLeafCount, "new field");
        Add(Schema.ChangedFields.Count(f => !f.IsMessage), "changed field");
        Add(Schema.RemovedFields.Count(f => !f.IsMessage), "removed field");
        Add(Schema.Enums.Count(e => e.IsNew), "new enum");
        Add(Schema.Enums.Count(e => !e.IsNew), "changed enum");
        Add(Schema.AddedMethods.Count, "new RPC");
        Add(Schema.RemovedMethods.Count, "removed RPC");
        if (Actions is { } a)
        {
            Add(a.Added.Count, "new action");
            Add(a.Changed.Count, "changed action");
            Add(a.Removed.Count, "removed action");
        }
        return parts.Count == 0 ? "no changes" : string.Join(", ", parts);
    }

    /// <summary>Z. B. "PTU 13273298".</summary>
    [JsonIgnore] public string Title => $"{Channel.ToUpperInvariant()} {ChangeNum}";
}

/// <summary>Splits a BuildKey "&lt;channel&gt;-&lt;changenum&gt;-&lt;buildid8&gt;".</summary>
public sealed record BuildKeyInfo(string Key, string Channel, long ChangeNum)
{
    public static BuildKeyInfo? TryParse(string key)
    {
        var parts = key.Split('-');
        if (parts.Length < 3) return null;
        if (!long.TryParse(parts[^2], out var change)) return null;
        return new BuildKeyInfo(key, string.Join('-', parts[..^2]), change);
    }
}

/// <summary>
/// Compares new builds with the previous build of the same channel and stores the result.
/// Action lists are saved per build as schemas\&lt;BuildKey&gt;.actions.json,
/// because ListTriggerableActions only answers while the game is running.
/// </summary>
public sealed class BuildChangeTracker
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly object _gate = new();
    private readonly Dictionary<string, BuildChanges?> _cache = new(StringComparer.Ordinal);
    private readonly SchemaCache _schemas;
    private readonly string? _recordingsDir;
    private bool _highlight = true;

    public BuildChangeTracker(string changesDirectory, SchemaCache schemas, string? recordingsDirectory = null)
    {
        ChangesDirectory = changesDirectory;
        _schemas = schemas;
        _recordingsDir = recordingsDirectory;
        Directory.CreateDirectory(changesDirectory);
        _highlight = LoadState()?.Highlight ?? true;
    }

    public string ChangesDirectory { get; }

    /// <summary>Increases with every change (new comparison, seen, switch).</summary>
    public long Version { get; private set; }

    /// <summary>Switch "Highlight changes since last build"; applies to all devices.</summary>
    public bool Highlight
    {
        get { lock (_gate) return _highlight; }
    }

    public void SetHighlight(bool on)
    {
        lock (_gate)
        {
            _highlight = on;
            WriteJson(Path.Combine(ChangesDirectory, "state.json"), new TrackerState { Highlight = on });
            Version++;
        }
    }

    public BuildChanges? Get(string buildKey)
    {
        lock (_gate) return GetLocked(buildKey);
    }

    public void MarkSeen(string buildKey)
    {
        lock (_gate)
        {
            if (GetLocked(buildKey) is not { } c) return;
            c.SeenUtc = DateTime.UtcNow;
            Save(c);
        }
    }

    /// <summary>Creates the schema comparison if there is none for this build yet.</summary>
    public BuildChanges? EnsureSchema(string buildKey, TelemetrySchema schema)
    {
        lock (_gate)
        {
            if (GetLocked(buildKey) is { } existing) return existing;
            if (BuildKeyInfo.TryParse(buildKey) is not { } info) return null;

            var c = new BuildChanges
            {
                BuildKey = buildKey,
                Channel = info.Channel,
                ChangeNum = info.ChangeNum.ToString(),
                DetectedUtc = DateTime.UtcNow,
            };
            var baseKey = FindBase(buildKey);
            var baseSchema = baseKey is null ? null : _schemas.TryLoadByKey(baseKey);
            if (baseKey is not null && baseSchema is not null)
            {
                c.BaseBuildKey = baseKey;
                c.BaseChangeNum = BuildKeyInfo.TryParse(baseKey)?.ChangeNum.ToString();
                c.Schema = SchemaDiff.Compare(baseSchema, schema);
                if (LoadActions(buildKey) is { Count: > 0 } known) DiffActions(c, baseSchema, known);
            }
            Save(c);
            return c;
        }
    }

    /// <summary>Saves the action list of the build and compares it with the base build.</summary>
    public BuildChanges? RecordActions(string buildKey, TelemetrySchema schema, IReadOnlyList<TriggerableAction> actions)
    {
        if (actions.Count == 0) return Get(buildKey);
        lock (_gate)
        {
            var path = ActionsPath(buildKey);
            var stored = LoadActions(buildKey);
            if (stored is null || !stored.SequenceEqual(actions)) WriteJson(path, actions.ToList());

            var c = GetLocked(buildKey);
            if (c is null)
            {
                c = EnsureSchema(buildKey, schema); // the lock is reentrant
                if (c is null) return null;
                if (c.Actions is not null) return c; // EnsureSchema has already compared the actions
            }
            if (c.BaseBuildKey is null) return c;
            var baseSchema = _schemas.TryLoadByKey(c.BaseBuildKey);
            if (baseSchema is null) return c;

            var before = c.Actions is null ? null : JsonSerializer.Serialize(c.Actions);
            DiffActions(c, baseSchema, actions);
            if (before != JsonSerializer.Serialize(c.Actions)) Save(c);
            return c;
        }
    }

    /// <summary>Catches up on comparisons for all existing schemas (oldest build first).</summary>
    public void Backfill()
    {
        foreach (var key in _schemas.ListKeys()
                     .Select(BuildKeyInfo.TryParse).OfType<BuildKeyInfo>()
                     .OrderBy(k => k.Channel, StringComparer.Ordinal).ThenBy(k => k.ChangeNum)
                     .Select(k => k.Key))
        {
            if (Get(key) is not null) continue;
            if (_schemas.TryLoadByKey(key) is { } s) EnsureSchema(key, s);
        }
    }

    /// <summary>Previous build of the same channel: the next lower ChangeNum under schemas\.</summary>
    public string? FindBase(string buildKey)
    {
        if (BuildKeyInfo.TryParse(buildKey) is not { } me) return null;
        return _schemas.ListKeys()
            .Select(BuildKeyInfo.TryParse).OfType<BuildKeyInfo>()
            .Where(k => k.Channel == me.Channel && k.ChangeNum < me.ChangeNum)
            .OrderByDescending(k => k.ChangeNum)
            .ThenByDescending(k => File.GetLastWriteTimeUtc(Path.Combine(_schemas.CacheDirectory, k.Key + ".desc")))
            .Select(k => k.Key)
            .FirstOrDefault();
    }

    public string ActionsPath(string buildKey) => Path.Combine(_schemas.CacheDirectory, buildKey + ".actions.json");

    /// <summary>Saved action list; otherwise from the newest recording of this build (meta.json).</summary>
    public List<TriggerableAction>? LoadActions(string buildKey)
    {
        var list = ReadJson<List<TriggerableAction>>(ActionsPath(buildKey));
        if (list is not null) return list;
        if (_recordingsDir is null || !Directory.Exists(_recordingsDir)) return null;
        try
        {
            foreach (var dir in new DirectoryInfo(_recordingsDir).GetDirectories().OrderByDescending(d => d.Name, StringComparer.Ordinal))
            {
                var meta = ReadJson<RecordingActions>(Path.Combine(dir.FullName, "meta.json"));
                if (meta is { Actions.Count: > 0 } && meta.BuildKey == buildKey)
                    return meta.Actions.Select(a => new TriggerableAction(a.Name, a.Category, a.Holdable)).ToList();
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    private void DiffActions(BuildChanges c, TelemetrySchema baseSchema, IReadOnlyList<TriggerableAction> actions)
    {
        if (!baseSchema.CanListActions)
        {
            c.ActionsFirstTime = true;
            c.ActionsNote = null;
            c.Actions = ActionDiff.Compare([], actions);
            return;
        }
        var old = LoadActions(c.BaseBuildKey!);
        if (old is null)
        {
            c.ActionsNote = $"Action list of build {c.BaseChangeNum} is not known – cannot compare.";
            c.Actions = new ActionDiffResult();
            return;
        }
        c.ActionsFirstTime = false;
        c.ActionsNote = null;
        c.Actions = ActionDiff.Compare(old, actions);
    }

    private BuildChanges? GetLocked(string buildKey)
    {
        if (_cache.TryGetValue(buildKey, out var c)) return c;
        c = ReadJson<BuildChanges>(PathFor(buildKey));
        if (c is not null) _cache[buildKey] = c;
        return c;
    }

    private void Save(BuildChanges c)
    {
        _cache[c.BuildKey] = c;
        WriteJson(PathFor(c.BuildKey), c);
        Version++;
    }

    private string PathFor(string buildKey) => Path.Combine(ChangesDirectory, buildKey + ".json");

    private TrackerState? LoadState() => ReadJson<TrackerState>(Path.Combine(ChangesDirectory, "state.json"));

    private static T? ReadJson<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteJson<T>(string path, T value)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
        File.Move(tmp, path, overwrite: true);
    }

    private sealed class TrackerState
    {
        public bool Highlight { get; set; } = true;
    }

    private sealed class RecordingActions
    {
        public string BuildKey { get; set; } = "";
        public List<TriggerableAction> Actions { get; set; } = [];
    }
}
