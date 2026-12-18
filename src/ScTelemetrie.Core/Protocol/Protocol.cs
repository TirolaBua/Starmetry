using System.Globalization;
using System.Runtime.CompilerServices;
using Google.Protobuf.Reflection;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using ScTelemetrie.Core.Schema;

namespace ScTelemetrie.Core.Protocol;

/// <summary>
/// gRPC client for sc.game.telemetry.v1.GameTelemetryService without generated code:
/// calls with raw bytes via CallInvoker, encoding/decoding via the runtime schema.
/// Connection: h2c (HTTP/2 without TLS) to 127.0.0.1:&lt;port&gt;.
/// </summary>
public sealed class TelemetryClient : IDisposable
{
    private static readonly Marshaller<byte[]> Raw = Marshallers.Create(b => b, b => b);

    private readonly GrpcChannel _channel;
    private readonly CallInvoker _invoker;
    private readonly TelemetrySchema _schema;

    private readonly Metadata? _headers;

    public string Address { get; }

    /// <summary>True if a passphrase is sent ("authorization: Bearer …", required from 5.0 RC1 on).</summary>
    public bool SendsPassphrase => _headers is not null;

    public TelemetryClient(string host, int port, TelemetrySchema schema, string? passphrase = null)
    {
        _schema = schema;
        if (!string.IsNullOrEmpty(passphrase))
            _headers = new Metadata { { "authorization", "Bearer " + passphrase } };
        Address = $"http://{host}:{port}";
        _channel = GrpcChannel.ForAddress(Address, new GrpcChannelOptions
        {
            MaxReceiveMessageSize = 16 * 1024 * 1024,
        });
        _invoker = _channel.CreateCallInvoker();
    }

    private Method<byte[], byte[]> MethodFor(string name, MethodType type)
    {
        if (_schema.FindMethod(name) is null)
            throw new NotSupportedException($"RPC {name} does not exist in this build.");
        return new Method<byte[], byte[]>(type, TelemetrySchema.ServiceName, name, Raw, Raw);
    }

    /// <summary>Returns decoded frames until the stream ends or is cancelled.</summary>
    public async IAsyncEnumerable<DecodedMessage> StreamAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var md = _schema.FindMethod(TelemetrySchema.MethodStream)!;
        await foreach (var bytes in StreamRawAsync(ct))
            yield return ProtoDecoder.Decode(md.OutputType, bytes);
    }

    /// <summary>Returns the frames as raw protobuf bytes (TelemetryStreamResponse), e.g. for recordings.</summary>
    public async IAsyncEnumerable<byte[]> StreamRawAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var method = MethodFor(TelemetrySchema.MethodStream, MethodType.ServerStreaming);
        var md = _schema.FindMethod(TelemetrySchema.MethodStream)!;
        var request = ProtoEncoder.Encode(md.InputType, new Dictionary<string, object?>());

        using var call = _invoker.AsyncServerStreamingCall(method, null, new CallOptions(headers: _headers, cancellationToken: ct), request);
        await foreach (var bytes in call.ResponseStream.ReadAllAsync(ct))
            yield return bytes;
    }

    public async Task<IReadOnlyList<TriggerableAction>> ListActionsAsync(CancellationToken ct = default)
    {
        var method = MethodFor(TelemetrySchema.MethodListActions, MethodType.Unary);
        var md = _schema.FindMethod(TelemetrySchema.MethodListActions)!;
        var request = ProtoEncoder.Encode(md.InputType, new Dictionary<string, object?>());
        var bytes = await _invoker.AsyncUnaryCall(method, null, new CallOptions(headers: _headers, cancellationToken: ct, deadline: DateTime.UtcNow.AddSeconds(5)), request);
        var msg = ProtoDecoder.Decode(md.OutputType, bytes);

        var list = new List<TriggerableAction>();
        for (var i = 0; ; i++)
        {
            var p = $"actions[{i}]";
            if (!msg.PresentMessages.Contains(p)) break;
            list.Add(new TriggerableAction(
                msg.Get<string>(p + ".action_name") ?? "",
                msg.Get<string>(p + ".category") ?? "",
                msg.Get<bool>(p + ".holdable")));
        }
        return list;
    }

    public async Task<TriggerResult> TriggerAsync(string actionName, uint? holdMs = null, CancellationToken ct = default)
    {
        var method = MethodFor(TelemetrySchema.MethodTrigger, MethodType.Unary);
        var md = _schema.FindMethod(TelemetrySchema.MethodTrigger)!;
        var request = ProtoEncoder.Encode(md.InputType, new Dictionary<string, object?>
        {
            ["action_name"] = actionName,
            ["hold_ms"] = holdMs,
        });
        var bytes = await _invoker.AsyncUnaryCall(method, null, new CallOptions(headers: _headers, cancellationToken: ct, deadline: DateTime.UtcNow.AddSeconds(5)), request);
        var msg = ProtoDecoder.Decode(md.OutputType, bytes);
        // proto3: status 0 (UNSPECIFIED) is omitted
        return new TriggerResult(msg.Get<string>("status") ?? "TRIGGER_GAME_ACTION_STATUS_UNSPECIFIED", msg.Get<string>("message") ?? "");
    }

    public void Dispose() => _channel.Dispose();
}

public sealed record TriggerableAction(string Name, string Category, bool Holdable);

public sealed record TriggerResult(string Status, string Message)
{
    public bool Ok => Status.EndsWith("_OK", StringComparison.Ordinal);
}

/// <summary>
/// Generic protobuf decoder based on a descriptor loaded at runtime.
/// (Google.Protobuf for C# has no DynamicMessage – checked with version 3.36.2.)
///
/// Result: flat field paths → values, e.g. "vehicle.state.flight.instruments.speed" → 123.4f.
/// Repeated fields get an index: "weapons.weapons[0].name".
/// Enums are returned as names. Unknown fields end up as "&lt;path&gt;.#&lt;number&gt;".
/// Note: proto3 omits 0/false/"" on the wire – missing paths mean the default value.
/// </summary>
public static class ProtoDecoder
{
    public static DecodedMessage Decode(MessageDescriptor descriptor, byte[] data)
    {
        var result = new DecodedMessage();
        DecodeInto(descriptor, data, "", result);
        return result;
    }

    private static void DecodeInto(MessageDescriptor descriptor, byte[] data, string prefix, DecodedMessage output)
    {
        var input = new CodedInputStream(data);
        var counters = new Dictionary<int, int>();
        uint tag;
        while ((tag = input.ReadTag()) != 0)
        {
            var number = WireFormat.GetTagFieldNumber(tag);
            var wireType = WireFormat.GetTagWireType(tag);
            var field = descriptor.FindFieldByNumber(number);

            if (field is null)
            {
                ReadUnknown(input, wireType, Join(prefix, "#" + number.ToString(CultureInfo.InvariantCulture)), output);
                continue;
            }

            var basePath = Join(prefix, field.Name);

            // packed repeated scalars (proto3 default for repeated numeric fields)
            if (field.IsRepeated && wireType == WireFormat.WireType.LengthDelimited && IsPackable(field.FieldType))
            {
                var packed = new CodedInputStream(input.ReadBytes().ToByteArray());
                while (!packed.IsAtEnd)
                {
                    var idx = Next(counters, number);
                    output.Values[$"{basePath}[{idx}]"] = ReadScalar(packed, field);
                }
                continue;
            }

            if (wireType != ExpectedWireType(field.FieldType))
            {
                // type does not match the schema → skip instead of reading it wrongly
                ReadUnknown(input, wireType, basePath + "?", output);
                continue;
            }

            var path = field.IsRepeated ? $"{basePath}[{Next(counters, number)}]" : basePath;

            if (field.FieldType == FieldType.Message)
            {
                output.PresentMessages.Add(path);
                DecodeInto(field.MessageType, input.ReadBytes().ToByteArray(), path, output);
            }
            else if (field.FieldType == FieldType.Group)
            {
                input.SkipLastField();
            }
            else
            {
                output.Values[path] = ReadScalar(input, field);
            }
        }
    }

    private static int Next(Dictionary<int, int> counters, int number)
    {
        counters.TryGetValue(number, out var i);
        counters[number] = i + 1;
        return i;
    }

    private static string Join(string prefix, string name) => prefix.Length == 0 ? name : $"{prefix}.{name}";

    private static object ReadScalar(CodedInputStream s, FieldDescriptor f) => f.FieldType switch
    {
        FieldType.Double => s.ReadDouble(),
        FieldType.Float => s.ReadFloat(),
        FieldType.Int64 => s.ReadInt64(),
        FieldType.UInt64 => s.ReadUInt64(),
        FieldType.Int32 => s.ReadInt32(),
        FieldType.Fixed64 => s.ReadFixed64(),
        FieldType.Fixed32 => s.ReadFixed32(),
        FieldType.Bool => s.ReadBool(),
        FieldType.String => s.ReadString(),
        FieldType.Bytes => s.ReadBytes().ToByteArray(),
        FieldType.UInt32 => s.ReadUInt32(),
        FieldType.SFixed32 => s.ReadSFixed32(),
        FieldType.SFixed64 => s.ReadSFixed64(),
        FieldType.SInt32 => s.ReadSInt32(),
        FieldType.SInt64 => s.ReadSInt64(),
        FieldType.Enum => EnumName(f, s.ReadEnum()),
        _ => throw new InvalidOperationException($"Not a scalar: {f.FieldType}"),
    };

    private static string EnumName(FieldDescriptor f, int number) =>
        f.EnumType.FindValueByNumber(number)?.Name ?? number.ToString(CultureInfo.InvariantCulture);

    private static void ReadUnknown(CodedInputStream input, WireFormat.WireType wireType, string path, DecodedMessage output)
    {
        switch (wireType)
        {
            case WireFormat.WireType.Varint: output.Unknown[path] = input.ReadUInt64(); break;
            case WireFormat.WireType.Fixed32: output.Unknown[path] = input.ReadFixed32(); break;
            case WireFormat.WireType.Fixed64: output.Unknown[path] = input.ReadFixed64(); break;
            case WireFormat.WireType.LengthDelimited: output.Unknown[path] = input.ReadBytes().ToByteArray(); break;
            default: input.SkipLastField(); break;
        }
    }

    internal static bool IsPackable(FieldType t) =>
        t is not (FieldType.String or FieldType.Bytes or FieldType.Message or FieldType.Group);

    internal static WireFormat.WireType ExpectedWireType(FieldType t) => t switch
    {
        FieldType.Double or FieldType.Fixed64 or FieldType.SFixed64 => WireFormat.WireType.Fixed64,
        FieldType.Float or FieldType.Fixed32 or FieldType.SFixed32 => WireFormat.WireType.Fixed32,
        FieldType.String or FieldType.Bytes or FieldType.Message => WireFormat.WireType.LengthDelimited,
        FieldType.Group => WireFormat.WireType.StartGroup,
        _ => WireFormat.WireType.Varint,
    };
}

public sealed class DecodedMessage
{
    public Dictionary<string, object> Values { get; } = new(StringComparer.Ordinal);
    public HashSet<string> PresentMessages { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, object> Unknown { get; } = new(StringComparer.Ordinal);

    public T? Get<T>(string path) => Values.TryGetValue(path, out var v) && v is T t ? t : default;
}

/// <summary>
/// Encodes a flat request message (only top-level scalar fields) based on the descriptor.
/// Enough for TriggerGameActionRequest (action_name, hold_ms) and empty requests.
/// Field numbers come from the schema of the build, not from compiled-in code.
/// </summary>
public static class ProtoEncoder
{
    public static byte[] Encode(MessageDescriptor descriptor, IReadOnlyDictionary<string, object?> fields)
    {
        using var ms = new MemoryStream();
        var output = new CodedOutputStream(ms);
        foreach (var (name, value) in fields)
        {
            if (value is null) continue;
            var f = descriptor.FindFieldByName(name)
                    ?? throw new ArgumentException($"{descriptor.FullName} has no field '{name}'.");
            if (f.IsRepeated || f.FieldType is FieldType.Message or FieldType.Group)
                throw new NotSupportedException($"Field '{name}': only simple scalar fields are supported.");

            output.WriteTag(f.FieldNumber, ProtoDecoder.ExpectedWireType(f.FieldType));
            switch (f.FieldType)
            {
                case FieldType.String: output.WriteString(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!); break;
                case FieldType.Bool: output.WriteBool(Convert.ToBoolean(value)); break;
                case FieldType.UInt32: output.WriteUInt32(Convert.ToUInt32(value)); break;
                case FieldType.Int32: output.WriteInt32(Convert.ToInt32(value)); break;
                case FieldType.UInt64: output.WriteUInt64(Convert.ToUInt64(value)); break;
                case FieldType.Int64: output.WriteInt64(Convert.ToInt64(value)); break;
                case FieldType.SInt32: output.WriteSInt32(Convert.ToInt32(value)); break;
                case FieldType.SInt64: output.WriteSInt64(Convert.ToInt64(value)); break;
                case FieldType.Float: output.WriteFloat(Convert.ToSingle(value)); break;
                case FieldType.Double: output.WriteDouble(Convert.ToDouble(value)); break;
                case FieldType.Fixed32: output.WriteFixed32(Convert.ToUInt32(value)); break;
                case FieldType.Fixed64: output.WriteFixed64(Convert.ToUInt64(value)); break;
                case FieldType.SFixed32: output.WriteSFixed32(Convert.ToInt32(value)); break;
                case FieldType.SFixed64: output.WriteSFixed64(Convert.ToInt64(value)); break;
                case FieldType.Enum:
                    var n = value is string s
                        ? f.EnumType.FindValueByName(s)?.Number ?? throw new ArgumentException($"Unknown enum value '{s}'.")
                        : Convert.ToInt32(value);
                    output.WriteEnum(n);
                    break;
                case FieldType.Bytes: output.WriteBytes(ByteString.CopyFrom((byte[])value)); break;
            }
        }
        output.Flush();
        return ms.ToArray();
    }
}
