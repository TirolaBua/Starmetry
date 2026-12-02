using System.Text.Json;
using Google.Protobuf;
using ScTelemetrie.Core.Protocol;
using ScTelemetrie.Core.Recording;
using ScTelemetrie.Core.Schema;

namespace ScTelemetrie.Tests;

public class DecoderTests
{
    private static byte[] Message(Action<CodedOutputStream> write)
    {
        using var ms = new MemoryStream();
        var o = new CodedOutputStream(ms);
        write(o);
        o.Flush();
        return ms.ToArray();
    }

    private static void Sub(CodedOutputStream o, int field, byte[] payload)
    {
        o.WriteTag(field, WireFormat.WireType.LengthDelimited);
        o.WriteBytes(ByteString.CopyFrom(payload));
    }

    [GameFact]
    public void DecodesNestedFieldsEnumsAndPackedRepeated()
    {
        var schema = TestData.Ptu;

        // VehicleFlightInstruments { speed=1:float, boost=5:{ engaged=1:true } }
        var instruments = Message(o =>
        {
            o.WriteTag(1, WireFormat.WireType.Fixed32); o.WriteFloat(123.5f);
            Sub(o, 5, Message(b => { b.WriteTag(1, WireFormat.WireType.Varint); b.WriteBool(true); }));
        });
        var flight = Message(o => Sub(o, 3, instruments));
        // VehicleShields { level=1, faces=2 packed }
        var shields = Message(o =>
        {
            o.WriteTag(1, WireFormat.WireType.Fixed32); o.WriteFloat(0.75f);
            var packed = Message(p => { p.WriteFloat(1f); p.WriteFloat(2f); p.WriteFloat(3f); });
            Sub(o, 2, packed);
        });
        // VehicleMasterModeState { mode=1 (enum SCM=2) }
        var master = Message(o => { o.WriteTag(1, WireFormat.WireType.Varint); o.WriteEnum(2); });
        var state = Message(o =>
        {
            o.WriteTag(1, WireFormat.WireType.LengthDelimited); o.WriteString("Gladius");
            Sub(o, 8, flight);
            Sub(o, 10, shields);
            Sub(o, 12, master);
            o.WriteTag(99, WireFormat.WireType.Varint); o.WriteUInt64(7); // unknown field
        });
        var vehicleFrame = Message(o => Sub(o, 2, state));
        var response = Message(o => Sub(o, 3, vehicleFrame));

        var d = ProtoDecoder.Decode(schema.StreamResponse!, response);

        Assert.Equal("Gladius", d.Values["vehicle.state.name"]);
        Assert.Equal(123.5f, d.Values["vehicle.state.flight.instruments.speed"]);
        Assert.Equal(true, d.Values["vehicle.state.flight.instruments.boost.engaged"]);
        Assert.Equal(0.75f, d.Values["vehicle.state.shields.level"]);
        Assert.Equal(3f, d.Values["vehicle.state.shields.faces[2]"]);
        Assert.Equal("VEHICLE_MASTER_MODE_SCM", d.Values["vehicle.state.master_mode.mode"]);
        Assert.Contains("vehicle.state.flight", d.PresentMessages);
        Assert.Equal(7UL, d.Unknown["vehicle.state.#99"]);
    }

    [GameFact]
    public void RepeatedMessagesGetIndex()
    {
        var schema = TestData.Ptu;
        var w0 = Message(o => { o.WriteTag(1, WireFormat.WireType.LengthDelimited); o.WriteString("A"); });
        var w1 = Message(o => { o.WriteTag(1, WireFormat.WireType.LengthDelimited); o.WriteString("B"); o.WriteTag(3, WireFormat.WireType.Varint); o.WriteBool(true); });
        var weapons = Message(o => { Sub(o, 4, w0); Sub(o, 4, w1); });
        var response = Message(o => Sub(o, 4, weapons));

        var d = ProtoDecoder.Decode(schema.StreamResponse!, response);
        Assert.Equal("A", d.Values["weapons.weapons[0].name"]);
        Assert.Equal("B", d.Values["weapons.weapons[1].name"]);
        Assert.Equal(true, d.Values["weapons.weapons[1].ready_to_fire"]);
    }

    [GameFact]
    public void EncoderEncodesTriggerRequestFromSchema()
    {
        var schema = TestData.Ptu;
        var md = schema.FindMethod(TelemetrySchema.MethodTrigger)!;
        var bytes = ProtoEncoder.Encode(md.InputType, new Dictionary<string, object?>
        {
            ["action_name"] = "v_lights",
            ["hold_ms"] = 250u,
        });
        var back = ProtoDecoder.Decode(md.InputType, bytes);
        Assert.Equal("v_lights", back.Values["action_name"]);
        Assert.Equal(250u, back.Values["hold_ms"]);
    }

    [GameFact]
    public void ListActionsResponseIsDecodable()
    {
        var schema = TestData.Ptu;
        var md = schema.FindMethod(TelemetrySchema.MethodListActions)!;
        var a = Message(o =>
        {
            o.WriteTag(1, WireFormat.WireType.LengthDelimited); o.WriteString("v_lights");
            o.WriteTag(2, WireFormat.WireType.LengthDelimited); o.WriteString("lights_controller");
        });
        var resp = Message(o => Sub(o, 1, a));
        var d = ProtoDecoder.Decode(md.OutputType, resp);
        Assert.Contains("actions[0]", d.PresentMessages);
        Assert.Equal("lights_controller", d.Values["actions[0].category"]);
    }
}

public class RecorderTests
{
    [GameFact]
    public void RecordingWritesRawBytesJsonlMarkersAndMeta()
    {
        var schema = TestData.Ptu;
        var baseDir = Path.Combine(Path.GetTempPath(), "sct-rec-" + Guid.NewGuid().ToString("N"));
        try
        {
            // frame: actor.vitals.heart_rate = 72 (field 7 in ActorVitals, ActorFrame.vitals=1, Response.actor=6)
            byte[] Msg(Action<CodedOutputStream> w) { using var ms = new MemoryStream(); var o = new CodedOutputStream(ms); w(o); o.Flush(); return ms.ToArray(); }
            var vitals = Msg(o => { o.WriteTag(7, WireFormat.WireType.Fixed32); o.WriteFloat(72f); });
            var actor = Msg(o => { o.WriteTag(1, WireFormat.WireType.LengthDelimited); o.WriteBytes(ByteString.CopyFrom(vitals)); });
            var raw = Msg(o => { o.WriteTag(6, WireFormat.WireType.LengthDelimited); o.WriteBytes(ByteString.CopyFrom(actor)); });
            var decoded = ProtoDecoder.Decode(schema.StreamResponse!, raw);

            string dir;
            using (var rec = new FrameRecorder(baseDir, new RecordingMeta { Channel = "PTU", Note = "Test" }, null))
            {
                dir = rec.Directory;
                rec.Write(DateTime.UtcNow, raw, decoded);
                rec.AddMarker("gear down");
                rec.Write(DateTime.UtcNow, raw, decoded);
                rec.AddTriggered("v_lights", "TRIGGER_GAME_ACTION_STATUS_OK", "");
                rec.UpdateActions([new TriggerableAction("v_lights", "lights_controller", false)]);
            }

            var frames = FrameRecorder.ReadBin(Path.Combine(dir, "frames.bin")).ToList();
            Assert.Equal(2, frames.Count);
            Assert.Equal(raw, frames[1].Raw);

            var lines = File.ReadAllLines(Path.Combine(dir, "frames.jsonl"));
            Assert.Equal(2, lines.Length);
            using var doc = JsonDocument.Parse(lines[0]);
            Assert.Equal(72, doc.RootElement.GetProperty("values").GetProperty("actor.vitals.heart_rate").GetDouble());

            var markers = File.ReadAllLines(Path.Combine(dir, "markers.jsonl"));
            Assert.Equal(2, markers.Length);
            Assert.Contains("gear down", markers[0]);
            Assert.Contains("v_lights", markers[1]);

            var meta = JsonSerializer.Deserialize<RecordingMeta>(File.ReadAllText(Path.Combine(dir, "meta.json")))!;
            Assert.Equal(2, meta.Frames);
            Assert.NotNull(meta.EndedUtc);
            Assert.Single(meta.Actions);
            Assert.Equal("Test", meta.Note);
        }
        finally
        {
            if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true);
        }
    }
}
