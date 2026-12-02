using Google.Protobuf.Reflection;
using Google.Protobuf;
using ScTelemetrie.Core.Protocol;
using ScTelemetrie.Core.Schema;

namespace ScTelemetrie.Tests;

public class SchemaTests
{
    [GameFact]
    public void PtuHasAllThreeRpcs()
    {
        var s = TestData.Ptu;
        Assert.True(s.CanStream);
        Assert.True(s.CanTrigger);
        Assert.True(s.CanListActions);
    }

    [GameFact]
    public void LiveCanOnlyStream()
    {
        var s = TestData.Live;
        Assert.True(s.CanStream);
        Assert.False(s.CanTrigger);
        Assert.False(s.CanListActions);
    }

    [GameTheory]
    [InlineData("vehicle.state.shields.level")]
    [InlineData("vehicle.state.health")]
    [InlineData("vehicle.state.master_mode.mode")]
    public void FieldsOnlyInPtu(string path)
    {
        Assert.True(TestData.Ptu.HasPath(path));
        Assert.False(TestData.Live.HasPath(path));
    }

    [GameTheory]
    [InlineData("vehicle.state.flight.instruments.speed")]
    [InlineData("actor.vitals.health.current")]
    [InlineData("weapons.weapons.name")]
    [InlineData("weapons.weapons[3].name")]
    public void CommonFields(string path)
    {
        Assert.True(TestData.Ptu.HasPath(path));
        Assert.True(TestData.Live.HasPath(path));
    }

    [Fact]
    public void ExtractorMatchesReference()
    {
        // only runs if SCT_TEST_EXE and SCT_TEST_REF are set.
        if (TestData.ExePath is not { } exe || TestData.RefPath is not { } refPath) return;

        var mine = SchemaExtractor.ExtractFromFile(exe);
        var reference = FileDescriptorSet.Parser.ParseFrom(File.ReadAllBytes(refPath));

        var a = mine.File.ToDictionary(f => f.Name, f => f.ToByteString());
        var b = reference.File.ToDictionary(f => f.Name, f => f.ToByteString());
        Assert.Equal(b.Keys.OrderBy(k => k), a.Keys.OrderBy(k => k));
        foreach (var (name, bytes) in b)
            Assert.True(bytes.Equals(a[name]), $"Difference in {name}");
    }

    [Fact]
    public void ExtractorFindsBlobInArtificialBuffer()
    {
        var fdp = new FileDescriptorProto { Name = "sc/game/telemetry/v1/x.proto", Package = "sc.game.telemetry.v1", Syntax = "proto3" };
        fdp.MessageType.Add(new DescriptorProto { Name = "M" });
        var blob = fdp.ToByteArray();

        // junk before and after; after it a tag that FileDescriptorProto does not have (field 13)
        var junk = new byte[] { 0x00, 0xFF, 0x0A, 0x05, (byte)'s', (byte)'c', (byte)'/' };
        var tail = new byte[] { 0x6A, 0x01, 0x00, 0xEE };
        var data = junk.Concat(blob).Concat(tail).ToArray();

        var set = SchemaExtractor.Extract(data);
        Assert.Single(set.File);
        Assert.Equal(fdp, set.File[0]);
    }
}

// Changes since the last build
public class BuildChangeTests
{
    private static string Fixture(string name) => TestData.GameFile(name);
    private static TelemetrySchema Load(string name) => TelemetrySchema.Load(File.ReadAllBytes(Fixture(name)));

    [GameFact]
    public void Ptu13273298Brings60NewPathsAnd3NewEnums()
    {
        var d = SchemaDiff.Compare(Load("ptu-13260598.desc"), Load("ptu-13273298.desc"));
        Assert.Equal(60, d.AddedFields.Count);
        Assert.Equal(46, d.AddedLeafCount);
        Assert.Empty(d.RemovedFields);
        Assert.Empty(d.ChangedFields);
        Assert.Empty(d.AddedMethods);
        Assert.Equal(["ActorOperatorMode", "GameState", "QuantumTravelState"], d.Enums.Select(e => e.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.All(d.Enums, e => Assert.True(e.IsNew));
        Assert.Contains(d.AddedFields, f => f.Path == "vehicle.state.quantum_travel.eta_seconds" && f.Type == "float");
        Assert.Contains(d.AddedFields, f => f.Path == "actor.state.location.hierarchy" && f.Type == "LocationName[]" && f.IsMessage);
    }

    [GameFact]
    public void SameSchemaGivesNoChange()
    {
        var d = SchemaDiff.Compare(Load("ptu-13248297.desc"), Load("ptu-13260598.desc"));
        Assert.True(d.IsEmpty);
    }

    [GameFact]
    public void LiveToPtuBringsActionsAndShields()
    {
        var d = SchemaDiff.Compare(TestData.Live, TestData.Ptu);
        Assert.Contains("TriggerGameAction", d.AddedMethods);
        Assert.Contains("ListTriggerableActions", d.AddedMethods);
        Assert.Contains(d.AddedFields, f => f.Path == "vehicle.state.shields");
        Assert.Contains(d.AddedFields, f => f.Path == "vehicle.state.master_mode.mode");
    }

    [Fact]
    public void ActionDiffFindsNewRemovedChanged()
    {
        var old = new List<TriggerableAction> { new("a", "x", false), new("b", "x", false), new("c", "y", false) };
        var cur = new List<TriggerableAction> { new("a", "x", false), new("b", "x", true), new("d", "y", false) };
        var d = ActionDiff.Compare(old, cur);
        Assert.Equal(["d"], d.Added.Select(a => a.Name));
        Assert.Equal(["c"], d.Removed.Select(a => a.Name));
        var ch = Assert.Single(d.Changed);
        Assert.Equal("b", ch.Name);
        Assert.False(ch.OldHoldable);
        Assert.True(ch.Holdable);
    }

    [Theory]
    [InlineData("ptu-13273298-194fb5bb", "ptu", 13273298L)]
    [InlineData("tech-preview-12-abcdef01", "tech-preview", 12L)]
    public void BuildKeyParse(string key, string channel, long change)
    {
        var k = BuildKeyInfo.TryParse(key);
        Assert.NotNull(k);
        Assert.Equal(channel, k.Channel);
        Assert.Equal(change, k.ChangeNum);
    }

    [Fact]
    public void BuildKeyWithoutManifestIsIgnored() =>
        Assert.Null(BuildKeyInfo.TryParse("ptu-x1a2b-20261125120000"));

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "sct-" + Guid.NewGuid().ToString("N"));
        public string Schemas => Path.Combine(Root, "schemas");
        public string Changes => Path.Combine(Root, "changes");
        public string Recordings => Path.Combine(Root, "recordings");
        public TempDir() { Directory.CreateDirectory(Schemas); Directory.CreateDirectory(Recordings); }
        public void Put(string fixture, string key) => File.Copy(Fixture(fixture), Path.Combine(Schemas, key + ".desc"));
        public BuildChangeTracker Tracker() => new(Changes, new SchemaCache(Schemas), Recordings);
        public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }
    }

    [GameFact]
    public void TrackerComparesWithPreviousBuildOfSameChannel()
    {
        using var t = new TempDir();
        t.Put("ptu-13248297.desc", "ptu-13248297-d0d37588");
        t.Put("ptu-13260598.desc", "ptu-13260598-672450b3");
        t.Put("ptu-13273298.desc", "ptu-13273298-194fb5bb");
        t.Put("live-13220821.desc", "live-13220821-80cee23f");
        var tr = t.Tracker();
        tr.Backfill();

        var c = tr.Get("ptu-13273298-194fb5bb")!;
        Assert.Equal("ptu-13260598-672450b3", c.BaseBuildKey);
        Assert.True(c.HasChanges);
        Assert.Equal("PTU 13273298", c.Title);
        Assert.StartsWith("46 new fields, 3 new enums", c.Summary());
        Assert.Null(c.Actions);

        Assert.False(tr.Get("ptu-13260598-672450b3")!.HasChanges);
        Assert.Null(tr.Get("ptu-13248297-d0d37588")!.BaseBuildKey); // oldest PTU: no base
        Assert.Null(tr.Get("live-13220821-80cee23f")!.BaseBuildKey); // LIVE is not compared with PTU
    }

    [GameFact]
    public void ActionsAreSavedAndComparedBaseFromRecording()
    {
        using var t = new TempDir();
        t.Put("ptu-13260598.desc", "ptu-1-aaaaaaaa");
        t.Put("ptu-13273298.desc", "ptu-2-bbbbbbbb");
        var rec = Path.Combine(t.Recordings, "20261123-184924-PTU");
        Directory.CreateDirectory(rec);
        File.WriteAllText(Path.Combine(rec, "meta.json"),
            """{ "BuildKey": "ptu-1-aaaaaaaa", "Actions": [ { "Name": "v_lights", "Category": "lights", "Holdable": false }, { "Name": "v_old", "Category": "x", "Holdable": false } ] }""");

        var tr = t.Tracker();
        var schema = TelemetrySchema.Load(File.ReadAllBytes(Fixture("ptu-13273298.desc")));
        var c = tr.RecordActions("ptu-2-bbbbbbbb", schema,
            [new("v_lights", "lights", false), new("v_new", "quantum", false)])!;

        Assert.NotNull(c.Actions);
        Assert.Equal(["v_new"], c.Actions.Added.Select(a => a.Name));
        Assert.Equal(["v_old"], c.Actions.Removed.Select(a => a.Name));
        Assert.Null(c.ActionsNote);
        Assert.True(File.Exists(tr.ActionsPath("ptu-2-bbbbbbbb")));
        Assert.Contains("1 new action", c.Summary());
    }

    [GameFact]
    public void BaseWithoutActionListGivesNote()
    {
        using var t = new TempDir();
        t.Put("ptu-13260598.desc", "ptu-1-aaaaaaaa");
        t.Put("ptu-13273298.desc", "ptu-2-bbbbbbbb");
        var tr = t.Tracker();
        var c = tr.RecordActions("ptu-2-bbbbbbbb", Load("ptu-13273298.desc"), [new("v_lights", "lights", false)])!;
        Assert.NotNull(c.ActionsNote);
        Assert.True(c.Actions!.IsEmpty);
    }

    [GameFact]
    public void BaseWithoutActionsMakesAllActionsNew()
    {
        using var t = new TempDir();
        t.Put("live-13220821.desc", "live-1-aaaaaaaa");
        t.Put("ptu-13248297.desc", "live-2-bbbbbbbb"); // LIVE gets 5.0
        var tr = t.Tracker();
        var c = tr.RecordActions("live-2-bbbbbbbb", TestData.Ptu, [new("v_lights", "lights", false), new("v_gear", "x", false)])!;
        Assert.True(c.ActionsFirstTime);
        Assert.Equal(2, c.Actions!.Added.Count);
    }

    [GameFact]
    public void SeenAndSwitchArePersisted()
    {
        using var t = new TempDir();
        t.Put("ptu-13260598.desc", "ptu-1-aaaaaaaa");
        t.Put("ptu-13273298.desc", "ptu-2-bbbbbbbb");
        var tr = t.Tracker();
        tr.Backfill();
        Assert.True(tr.Highlight);
        tr.MarkSeen("ptu-2-bbbbbbbb");
        tr.SetHighlight(false);

        var again = t.Tracker();
        Assert.NotNull(again.Get("ptu-2-bbbbbbbb")!.SeenUtc);
        Assert.False(again.Highlight);
    }
}
