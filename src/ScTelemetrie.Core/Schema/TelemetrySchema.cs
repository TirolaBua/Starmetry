using System.Collections.Concurrent;
using Google.Protobuf.Reflection;
using Google.Protobuf;
using ScTelemetrie.Core.Channels;

namespace ScTelemetrie.Core.Schema;

/// <summary>
/// Telemetry schema of a build, loaded at runtime.
/// Field paths are relative to TelemetryStreamResponse, e.g. "vehicle.state.flight.instruments.speed".
/// </summary>
public sealed class TelemetrySchema
{
    public const string Package = "sc.game.telemetry.v1";
    public const string ServiceName = Package + ".GameTelemetryService";
    public const string StreamResponseName = Package + ".TelemetryStreamResponse";

    public const string MethodStream = "TelemetryStream";
    public const string MethodTrigger = "TriggerGameAction";
    public const string MethodListActions = "ListTriggerableActions";

    private readonly Dictionary<string, MessageDescriptor> _messages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SchemaField> _fieldsByPath = new(StringComparer.Ordinal);

    public FileDescriptorSet Source { get; }
    public IReadOnlyList<FileDescriptor> Files { get; }
    public ServiceDescriptor? Service { get; }
    public MessageDescriptor? StreamResponse { get; }

    /// <summary>All fields below TelemetryStreamResponse (messages and leaves).</summary>
    public IReadOnlyList<SchemaField> Fields { get; }

    private TelemetrySchema(FileDescriptorSet source)
    {
        Source = source;
        Files = FileDescriptor.BuildFromByteStrings(source.File.Select(f => f.ToByteString()));

        foreach (var file in Files)
        foreach (var msg in file.MessageTypes)
            Register(msg);

        Service = Files.SelectMany(f => f.Services).FirstOrDefault(s => s.FullName == ServiceName);
        StreamResponse = FindMessage(StreamResponseName);

        var fields = new List<SchemaField>();
        if (StreamResponse is not null)
            Walk(StreamResponse, "", fields, []);
        Fields = fields;
        foreach (var f in fields) _fieldsByPath[f.Path] = f;
    }

    public static TelemetrySchema Load(FileDescriptorSet set) => new(set);

    public static TelemetrySchema Load(byte[] descriptorSetBytes) =>
        new(FileDescriptorSet.Parser.ParseFrom(descriptorSetBytes));

    private void Register(MessageDescriptor msg)
    {
        _messages[msg.FullName] = msg;
        foreach (var nested in msg.NestedTypes) Register(nested);
    }

    public MessageDescriptor? FindMessage(string fullName) =>
        _messages.TryGetValue(fullName.TrimStart('.'), out var m) ? m : null;

    public MethodDescriptor? FindMethod(string name) =>
        Service?.Methods.FirstOrDefault(m => m.Name == name);

    public bool HasMethod(string name) => FindMethod(name) is not null;

    public bool CanStream => HasMethod(MethodStream);
    public bool CanTrigger => HasMethod(MethodTrigger);
    public bool CanListActions => HasMethod(MethodListActions);

    /// <summary>Does this build have the field path? Indices like "[0]" are ignored.</summary>
    public bool HasPath(string path) => _fieldsByPath.ContainsKey(StripIndices(path));

    public SchemaField? GetField(string path) =>
        _fieldsByPath.TryGetValue(StripIndices(path), out var f) ? f : null;

    public static string StripIndices(string path)
    {
        if (!path.Contains('[')) return path;
        var sb = new System.Text.StringBuilder(path.Length);
        var depth = 0;
        foreach (var c in path)
        {
            if (c == '[') depth++;
            else if (c == ']') depth--;
            else if (depth == 0) sb.Append(c);
        }
        return sb.ToString();
    }

    private static void Walk(MessageDescriptor msg, string prefix, List<SchemaField> output, HashSet<string> stack)
    {
        if (!stack.Add(msg.FullName)) return; // Zyklusschutz
        foreach (var field in msg.Fields.InFieldNumberOrder())
        {
            var path = prefix.Length == 0 ? field.Name : $"{prefix}.{field.Name}";
            output.Add(new SchemaField(path, field));
            if (field.FieldType == FieldType.Message)
                Walk(field.MessageType, path, output, stack);
        }
        stack.Remove(msg.FullName);
    }

    /// <summary>Saves the schema as a FileDescriptorSet (.desc, compatible with protoc --descriptor_set_in).</summary>
    public byte[] ToBytes() => Source.ToByteArray();
}

public sealed record SchemaField(string Path, FieldDescriptor Descriptor)
{
    public bool IsMessage => Descriptor.FieldType == FieldType.Message;
    public bool IsRepeated => Descriptor.IsRepeated;
    public string TypeName => Descriptor.FieldType switch
    {
        FieldType.Message => Descriptor.MessageType.Name,
        FieldType.Enum => Descriptor.EnumType.Name,
        var t => t.ToString().ToLowerInvariant(),
    };
    public int Depth => Path.Count(c => c == '.');
}

/// <summary>
/// Keeps one extracted schema per channel build as schemas/&lt;BuildKey&gt;.desc.
/// When the build changes (new BuildKey), it is extracted again.
/// </summary>
public sealed class SchemaCache
{
    private readonly string _directory;
    private readonly ConcurrentDictionary<string, TelemetrySchema> _loaded = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public SchemaCache(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
    }

    public string CacheDirectory => _directory;

    public string PathFor(GameChannel channel) => Path.Combine(_directory, channel.BuildKey + ".desc");

    public bool IsCached(GameChannel channel) => File.Exists(PathFor(channel));

    /// <summary>All BuildKeys that have a schema under schemas\.</summary>
    public IReadOnlyList<string> ListKeys()
    {
        try
        {
            return Directory.GetFiles(_directory, "*.desc").Select(f => Path.GetFileNameWithoutExtension(f)!).ToList();
        }
        catch (IOException)
        {
            return [];
        }
    }

    /// <summary>Schema of a build (also one no longer installed) from schemas\&lt;key&gt;.desc.</summary>
    public TelemetrySchema? TryLoadByKey(string key)
    {
        if (_loaded.TryGetValue(key, out var s)) return s;
        var path = Path.Combine(_directory, key + ".desc");
        try
        {
            if (!File.Exists(path)) return null;
            s = TelemetrySchema.Load(File.ReadAllBytes(path));
            _loaded[key] = s;
            return s;
        }
        catch (Exception e) when (e is IOException or Google.Protobuf.InvalidProtocolBufferException or InvalidOperationException)
        {
            return null;
        }
    }

    public TelemetrySchema? TryGetLoaded(GameChannel channel) =>
        _loaded.TryGetValue(channel.BuildKey, out var s) ? s : null;

    public async Task<TelemetrySchema> GetOrExtractAsync(GameChannel channel, bool force = false, CancellationToken ct = default)
    {
        var key = channel.BuildKey;
        if (!force && _loaded.TryGetValue(key, out var cached)) return cached;

        var gate = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (!force && _loaded.TryGetValue(key, out cached)) return cached;

            var path = PathFor(channel);
            TelemetrySchema schema;
            if (!force && File.Exists(path))
            {
                schema = TelemetrySchema.Load(await File.ReadAllBytesAsync(path, ct));
            }
            else
            {
                var set = await Task.Run(() => SchemaExtractor.ExtractFromFile(channel.ExePath), ct);
                if (set.File.Count == 0)
                    throw new InvalidOperationException($"No telemetry protos found in {channel.ExePath}.");
                schema = TelemetrySchema.Load(set);
                var tmp = path + ".tmp";
                await File.WriteAllBytesAsync(tmp, schema.ToBytes(), ct);
                File.Move(tmp, path, overwrite: true);
            }

            _loaded[key] = schema;
            return schema;
        }
        finally
        {
            gate.Release();
        }
    }
}
