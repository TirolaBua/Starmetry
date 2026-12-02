using System.Text;
using Google.Protobuf;
using Google.Protobuf.Reflection;

namespace ScTelemetrie.Core.Schema;

/// <summary>
/// Reads the telemetry schemas from StarCitizen.exe.
///
/// The exe contains every telemetry .proto file as a serialized <see cref="FileDescriptorProto"/>.
/// Such a record starts with field 1 (name): tag 0x0A, length as a varint, file name.
/// The search looks for the file name (prefix <see cref="DefaultPrefix"/>); tag and length must precede it.
/// From the tag on, fields are read one by one as long as field number and wire type match a field of
/// FileDescriptorProto (taken from protobuf reflection, not maintained by hand). The record only
/// counts if it parses and the name read equals the name found.
///
/// The idea of getting the schemas out of the exe this way comes from github.com/zoomphoto/Star-Citizen-Telemetry.
/// This code is an independent implementation.
/// </summary>
public static class SchemaExtractor
{
    public static readonly byte[] DefaultPrefix = "sc/game/telemetry/v1/"u8.ToArray();

    private const byte NameTag = (1 << 3) | (byte)WireFormat.WireType.LengthDelimited; // 0x0A
    private const int MaxLengthBytes = 2; // file names up to 16383 characters

    /// <summary>Field number → allowed wire types, from the descriptor of FileDescriptorProto.</summary>
    private static readonly Dictionary<int, WireFormat.WireType[]> RecordFields =
        FileDescriptorProto.Descriptor.Fields.InFieldNumberOrder()
            .ToDictionary(f => f.FieldNumber, AllowedWireTypes);

    public static FileDescriptorSet ExtractFromFile(string exePath, byte[]? prefix = null) =>
        Extract(File.ReadAllBytes(exePath), prefix);

    public static FileDescriptorSet Extract(ReadOnlySpan<byte> data, byte[]? prefix = null)
    {
        prefix ??= DefaultPrefix;
        var files = new SortedDictionary<string, FileDescriptorProto>(StringComparer.Ordinal);

        var from = 0;
        while (from < data.Length)
        {
            var offset = data[from..].IndexOf(prefix);
            if (offset < 0) break;
            var hit = from + offset;
            from = hit + 1;

            if (TryReadRecord(data, hit, out var file) && !files.ContainsKey(file.Name))
                files.Add(file.Name, file);
        }

        var set = new FileDescriptorSet();
        set.File.AddRange(DependenciesFirst(files.Values));
        return set;
    }

    /// <summary>Tries to read a record at a hit of the file name (position <paramref name="nameStart"/>).</summary>
    private static bool TryReadRecord(ReadOnlySpan<byte> data, int nameStart, out FileDescriptorProto file)
    {
        file = null!;
        for (var lengthBytes = 1; lengthBytes <= MaxLengthBytes; lengthBytes++)
        {
            var tagPos = nameStart - lengthBytes - 1;
            if (tagPos < 0 || data[tagPos] != NameTag) continue;

            var p = tagPos + 1;
            if (!TryReadVarint(data, ref p, out var nameLength) || p != nameStart) continue;
            if (nameLength > (ulong)(data.Length - nameStart)) continue;

            var name = data.Slice(nameStart, (int)nameLength);
            if (!LooksLikeProtoFileName(name)) continue;

            var record = data[tagPos..RecordEnd(data, tagPos)];
            try
            {
                file = FileDescriptorProto.Parser.ParseFrom(record);
            }
            catch (InvalidProtocolBufferException)
            {
                continue;
            }
            if (file.Name == Encoding.ASCII.GetString(name)) return true;
        }
        return false;
    }

    /// <summary>End of the record: after the last field that matches FileDescriptorProto.</summary>
    internal static int RecordEnd(ReadOnlySpan<byte> data, int start)
    {
        var end = start;
        var p = start;
        while (TryReadVarint(data, ref p, out var key))
        {
            var number = key >> 3;
            var wireType = (WireFormat.WireType)(key & 7);
            if (number > int.MaxValue || !RecordFields.TryGetValue((int)number, out var allowed)
                || !allowed.Contains(wireType) || !TrySkipValue(data, ref p, wireType))
                break;
            end = p;
        }
        return end;
    }

    private static bool TrySkipValue(ReadOnlySpan<byte> data, ref int p, WireFormat.WireType wireType)
    {
        int size;
        switch (wireType)
        {
            case WireFormat.WireType.Varint:
                return TryReadVarint(data, ref p, out _);
            case WireFormat.WireType.Fixed32:
                size = 4;
                break;
            case WireFormat.WireType.Fixed64:
                size = 8;
                break;
            case WireFormat.WireType.LengthDelimited:
                if (!TryReadVarint(data, ref p, out var length) || length > (ulong)(data.Length - p)) return false;
                size = (int)length;
                break;
            default:
                return false; // FileDescriptorProto has no groups
        }
        if (size > data.Length - p) return false;
        p += size;
        return true;
    }

    private static WireFormat.WireType[] AllowedWireTypes(FieldDescriptor field)
    {
        var natural = field.FieldType switch
        {
            FieldType.String or FieldType.Bytes or FieldType.Message => WireFormat.WireType.LengthDelimited,
            FieldType.Group => WireFormat.WireType.StartGroup,
            FieldType.Fixed32 or FieldType.SFixed32 or FieldType.Float => WireFormat.WireType.Fixed32,
            FieldType.Fixed64 or FieldType.SFixed64 or FieldType.Double => WireFormat.WireType.Fixed64,
            _ => WireFormat.WireType.Varint, // Ganzzahlen, Bool, Enum
        };
        // repeated numeric fields may also come packed (LengthDelimited)
        return field.IsRepeated && natural != WireFormat.WireType.LengthDelimited
            ? [natural, WireFormat.WireType.LengthDelimited]
            : [natural];
    }

    private static bool LooksLikeProtoFileName(ReadOnlySpan<byte> name)
    {
        var suffix = ".proto"u8;
        if (name.Length <= suffix.Length || !name.EndsWith(suffix)) return false;
        foreach (var c in name[..^suffix.Length])
        {
            if (char.IsAsciiLetterOrDigit((char)c) || c is (byte)'_' or (byte)'-' or (byte)'/') continue;
            return false;
        }
        return true;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int p, out ulong value)
    {
        value = 0;
        for (var i = 0; i < 10 && p < data.Length; i++)
        {
            var b = data[p++];
            value |= (ulong)(b & 0x7F) << (7 * i);
            if (b < 0x80) return true;
        }
        return false;
    }

    /// <summary>
    /// Orders the files so that every dependency comes before the file that needs it
    /// (required by FileDescriptor.BuildFromByteStrings). On a cycle the rest is appended unchanged.
    /// </summary>
    private static List<FileDescriptorProto> DependenciesFirst(IEnumerable<FileDescriptorProto> files)
    {
        var pending = files.ToList();
        var present = pending.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<FileDescriptorProto>(pending.Count);

        while (pending.Count > 0)
        {
            var ready = pending.Where(f => f.Dependency.All(d => !present.Contains(d) || placed.Contains(d))).ToList();
            if (ready.Count == 0) ready = pending; // cycle: cannot be resolved
            foreach (var f in ready)
            {
                ordered.Add(f);
                placed.Add(f.Name);
            }
            pending = pending.Except(ready).ToList();
        }
        return ordered;
    }
}
