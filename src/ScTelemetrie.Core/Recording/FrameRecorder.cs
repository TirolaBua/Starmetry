using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ScTelemetrie.Core.Protocol;

namespace ScTelemetrie.Core.Recording;

/// <summary>
/// Writes a recording of the telemetry stream into its own folder:
///   frames.bin   – raw bytes per frame: int64 Unix ms (LE), int32 length (LE), bytes (TelemetryStreamResponse)
///   frames.jsonl – one line per frame with the decoded field paths (readable, for analysis)
///   markers.jsonl– markers with timestamp and text ("gear deployed" …)
///   meta.json    – channel, build, port, action list, start/end, number of frames
/// The raw bytes allow exact re-decoding with any schema.
/// </summary>
public sealed class FrameRecorder : IDisposable
{
    // keep non-ASCII characters readable (local files only, no HTML context)
    private static readonly JsonSerializerOptions MetaJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private static readonly JsonSerializerOptions LineJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly object _gate = new();
    private readonly FileStream _bin;
    private readonly StreamWriter _jsonl;
    private readonly StreamWriter _markers;
    private readonly RecordingMeta _meta;
    private bool _closed;

    public string Directory { get; }
    public DateTime StartedUtc { get; }
    public TimeSpan? Limit { get; }
    public int Frames { get; private set; }
    public long RawBytes { get; private set; }
    public int MarkerCount { get; private set; }

    public FrameRecorder(string baseDirectory, RecordingMeta meta, TimeSpan? limit)
    {
        StartedUtc = DateTime.UtcNow;
        Limit = limit;
        _meta = meta;
        _meta.StartedUtc = StartedUtc;

        var name = $"{StartedUtc.ToLocalTime():yyyyMMdd-HHmmss}-{Sanitize(meta.Channel)}";
        Directory = Path.Combine(baseDirectory, name);
        System.IO.Directory.CreateDirectory(Directory);

        _bin = new FileStream(Path.Combine(Directory, "frames.bin"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        _jsonl = new StreamWriter(Path.Combine(Directory, "frames.jsonl"), false, new UTF8Encoding(false));
        _markers = new StreamWriter(Path.Combine(Directory, "markers.jsonl"), false, new UTF8Encoding(false));
        WriteMeta();
    }

    public bool LimitReached => Limit is { } l && DateTime.UtcNow - StartedUtc >= l;

    public void Write(DateTime timeUtc, byte[] raw, DecodedMessage decoded)
    {
        lock (_gate)
        {
            if (_closed) return;
            var ms = new DateTimeOffset(timeUtc).ToUnixTimeMilliseconds();

            Span<byte> header = stackalloc byte[12];
            BinaryPrimitives.WriteInt64LittleEndian(header, ms);
            BinaryPrimitives.WriteInt32LittleEndian(header[8..], raw.Length);
            _bin.Write(header);
            _bin.Write(raw);

            using (var buffer = new MemoryStream())
            {
                using (var w = new Utf8JsonWriter(buffer, WriterOptions))
                {
                    w.WriteStartObject();
                    w.WriteString("t", timeUtc.ToString("O", CultureInfo.InvariantCulture));
                    w.WriteNumber("i", Frames);
                    w.WriteNumber("bytes", raw.Length);
                    w.WriteStartObject("values");
                    foreach (var (k, v) in decoded.Values.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                        WriteValue(w, k, v);
                    w.WriteEndObject();
                    if (decoded.Unknown.Count > 0)
                    {
                        w.WriteStartObject("unknown");
                        foreach (var (k, v) in decoded.Unknown)
                            WriteValue(w, k, v);
                        w.WriteEndObject();
                    }
                    w.WriteEndObject();
                }
                _jsonl.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            }

            Frames++;
            RawBytes += raw.Length;
            if (Frames % 50 == 0)
            {
                _bin.Flush();
                _jsonl.Flush();
            }
        }
    }

    public void AddMarker(string text)
    {
        lock (_gate)
        {
            if (_closed) return;
            AddMarkerUnlocked(text);
        }
    }

    public void UpdateActions(IEnumerable<TriggerableAction> actions)
    {
        lock (_gate)
        {
            if (_closed) return;
            _meta.Actions = actions.Select(a => new RecordedAction(a.Name, a.Category, a.Holdable)).ToList();
            WriteMeta();
        }
    }

    public void AddTriggered(string action, string status, string message)
    {
        lock (_gate)
        {
            if (_closed) return;
            AddMarkerUnlocked($"[action] {action} → {status} {message}".TrimEnd());
        }
    }

    private void AddMarkerUnlocked(string text)
    {
        var line = JsonSerializer.Serialize(new
        {
            t = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            frame = Frames,
            text,
        }, LineJson);
        _markers.WriteLine(line);
        _markers.Flush();
        MarkerCount++;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            _meta.EndedUtc = DateTime.UtcNow;
            _meta.Frames = Frames;
            _meta.RawBytes = RawBytes;
            WriteMeta();
            _bin.Dispose();
            _jsonl.Dispose();
            _markers.Dispose();
        }
    }

    private void WriteMeta() =>
        File.WriteAllText(Path.Combine(Directory, "meta.json"), JsonSerializer.Serialize(_meta, MetaJson));

    private static void WriteValue(Utf8JsonWriter w, string name, object v)
    {
        switch (v)
        {
            case float f when float.IsFinite(f): w.WriteNumber(name, f); break;
            case double d when double.IsFinite(d): w.WriteNumber(name, d); break;
            case float or double: w.WriteString(name, Convert.ToString(v, CultureInfo.InvariantCulture)); break;
            case bool b: w.WriteBoolean(name, b); break;
            case int i: w.WriteNumber(name, i); break;
            case uint u: w.WriteNumber(name, u); break;
            case long l: w.WriteNumber(name, l); break;
            case ulong ul: w.WriteNumber(name, ul); break;
            case byte[] bytes: w.WriteString(name, Convert.ToBase64String(bytes)); break;
            default: w.WriteString(name, v.ToString()); break;
        }
    }

    private static string Sanitize(string s) =>
        new(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());

    /// <summary>Reads frames.bin back in (for analysis and tests).</summary>
    public static IEnumerable<(DateTime TimeUtc, byte[] Raw)> ReadBin(string path)
    {
        using var fs = File.OpenRead(path);
        Span<byte> header = stackalloc byte[12];
        var result = new List<(DateTime, byte[])>();
        while (fs.Read(header) == 12)
        {
            var ms = BinaryPrimitives.ReadInt64LittleEndian(header);
            var len = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
            var raw = new byte[len];
            fs.ReadExactly(raw);
            result.Add((DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime, raw));
        }
        return result;
    }
}

public sealed class RecordingMeta
{
    public string Channel { get; set; } = "";
    public string BuildKey { get; set; } = "";
    public string Branch { get; set; } = "";
    public string ChangeNum { get; set; } = "";
    public string SchemaFile { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string Note { get; set; } = "";
    public string AppVersion { get; set; } = typeof(FrameRecorder).Assembly.GetName().Version?.ToString() ?? "";
    public DateTime StartedUtc { get; set; }
    public DateTime? EndedUtc { get; set; }
    public int Frames { get; set; }
    public long RawBytes { get; set; }
    public List<RecordedAction> Actions { get; set; } = [];
}

public sealed record RecordedAction(string Name, string Category, bool Holdable);
