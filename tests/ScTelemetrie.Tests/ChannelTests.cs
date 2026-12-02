using System.Net;
using System.Text;
using ScTelemetrie.Core.Catalog;
using ScTelemetrie.Core.Channels;
using ScTelemetrie.Core.Security;

namespace ScTelemetrie.Tests;

public class ChannelTests
{
    private const string PtuManifest = """
        {
            "Data": {
                "Branch": "sc-alpha-5.0.0",
                "BuildDateStamp": "Fri Nov 20 2026",
                "BuildId": "d0d37588-b566-41aa-aa5d-1b39518a1ad7",
                "BuildTimeStamp": "09:51:58 PM CST",
                "Config": "shipping",
                "Platform": "pc",
                "RequestedP4ChangeNum": "13248297",
                "Shelved_Change": "13189109",
                "Tag": "public",
                "Version": "5.0.202.10025"
            }
        }
        """;

    [Fact]
    public void ManifestIsRead()
    {
        var m = BuildManifest.Parse(new MemoryStream(Encoding.UTF8.GetBytes(PtuManifest)));
        Assert.Equal("sc-alpha-5.0.0", m.Branch);
        Assert.Equal("13248297", m.ChangeNum);
        Assert.Equal("sc-alpha-5.0.0 / 13248297", m.Display);
    }

    [Fact]
    public void ScannerOnlyFindsFoldersWithExe()
    {
        var root = Path.Combine(Path.GetTempPath(), "sct-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "PTU", "Bin64"));
            File.WriteAllText(Path.Combine(root, "PTU", "Bin64", "StarCitizen.exe"), "x");
            File.WriteAllText(Path.Combine(root, "PTU", "build_manifest.id"), PtuManifest);
            Directory.CreateDirectory(Path.Combine(root, "HOTFIX")); // without exe
            Directory.CreateDirectory(Path.Combine(root, "CUSTOM_NAME", "Bin64"));
            File.WriteAllText(Path.Combine(root, "CUSTOM_NAME", "Bin64", "StarCitizen.exe"), "y");

            var channels = ChannelScanner.Scan(root);
            Assert.Equal(["CUSTOM_NAME", "PTU"], channels.Select(c => c.Name).Order());
            var ptu = channels.Single(c => c.Name == "PTU");
            Assert.StartsWith("ptu-13248297-d0d37588", ptu.BuildKey);
            Assert.Null(channels.Single(c => c.Name == "CUSTOM_NAME").Manifest);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void UserCfgReadsPortAndSwitches()
    {
        var cfg = UserCfg.Parse("""
            ; comment
            server.game.telemetry.enabled = 1
            -- another comment
            grpc.client.server.port 50051
            """);
        Assert.True(cfg.IsOn(UserCfg.TelemetryEnabled));
        Assert.False(cfg.IsOn(UserCfg.TriggerActionsEnabled));
        Assert.Equal(50051, cfg.Port);

        Assert.Equal(2942, UserCfg.Parse("grpc.client.server.address = 127.0.0.1:2942").Port);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("192.168.1.20", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.20.1.1", true)]
    [InlineData("172.32.1.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("2001:db8::1", false)]
    [InlineData("::ffff:192.168.0.3", true)]
    public void PrivateNetworks(string ip, bool expected) =>
        Assert.Equal(expected, NetworkPolicy.IsPrivate(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("v_self_destruct", true)]
    [InlineData("v_power_set_off", true)]
    [InlineData("v_power_set_off_shields", true)]
    [InlineData("v_power_set_on", false)]
    [InlineData("v_lights", false)]
    public void DangerousActions(string name, bool expected) =>
        Assert.Equal(expected, UiCatalog.IsDangerous(name));

    [Fact]
    public void EnumShortName() =>
        Assert.Equal("SCM", UiCatalog.ShortEnum("VEHICLE_MASTER_MODE_SCM", "VehicleMasterMode"));
}

public class FormatTests
{
    private static readonly System.Globalization.CultureInfo De = System.Globalization.CultureInfo.GetCultureInfo("de-AT");

    [Theory]
    [InlineData(0, "0", "m")]
    [InlineData(999.4, "999", "m")]
    [InlineData(1000, "1,0", "km")]
    [InlineData(12345, "12,3", "km")]
    [InlineData(250000, "250", "km")]
    [InlineData(99_999_000, "99 999", "km")]
    public void Distance(double meters, string value, string unit)
    {
        var r = ScTelemetrie.Core.Catalog.UiCatalog.FormatDistance(meters, De);
        Assert.NotNull(r);
        Assert.Equal(unit, r.Value.Unit);
        Assert.Equal(value, r.Value.Value.Replace(' ', ' '));
    }

    [Fact]
    public void DistanceAbove99999KmIsEmpty() =>
        Assert.Null(ScTelemetrie.Core.Catalog.UiCatalog.FormatDistance(100_000_001, De));
}

public class DetectionTests
{
    // excerpts from real Game.log files, unchanged
    private const string PtuLog = """
        <2026-11-22T08:06:14.726Z> Shader Quality changed. Rebuilding all pipelines.
        <2026-11-22T08:06:14.726Z> [Notice] <Register Service> Service 'sc.game.telemetry.v1.GameTelemetryService' registered [Team_OnlineTech][gRPC]
        <2026-11-22T08:06:14.726Z> [Notice] <Service Startup> Services started with: [Team_OnlineTech][gRPC]
        <2026-11-22T08:06:14.726Z>    Endpoint '127.0.0.1:2942' Secured: False
        <2026-11-22T08:06:14.726Z>    Service 'sc.game.telemetry.v1.GameTelemetryService'
        <2026-11-22T08:06:14.728Z> [Notice] <GameTelemetry> Local services server is running on 127.0.0.1:2942 [Team_GameServices][Services]
        <2026-11-22T08:06:14.736Z> [Notice] <GI Startup> GI not enabled [Team_Graphics][Graphics]
        """;

    private const string LiveLog = """
        <2026-11-22T13:36:35.591Z> [Notice] <Register Service> Service 'sc.game.telemetry.v1.GameTelemetryService' registered [Team_OnlineTech][gRPC]
        <2026-11-22T13:36:35.591Z> [Notice] <Service Startup> Services started with: [Team_OnlineTech][gRPC]
        <2026-11-22T13:36:35.591Z>    Endpoint '127.0.0.1:4321' Secured: False
        <2026-11-22T13:36:35.591Z>    Service 'sc.game.telemetry.v1.GameTelemetryService'
        <2026-11-22T13:36:35.593Z> [Notice] <GRPC Server> Services configured: 1 [Team_OnlineTech][gRPC]
        <2026-11-22T13:36:35.593Z>    [sc.game.telemetry.v1.GameTelemetryService]: 127.0.0.1:4321 [Insecure]
        """;

    [Fact]
    public void PortFromPtuLog() => Assert.Equal(2942, GameLog.Parse(PtuLog)!.Port);

    [Fact]
    public void PortFromLiveLog() => Assert.Equal(4321, GameLog.Parse(LiveLog)!.Port);

    [Fact]
    public void FallbackWithoutEndpointBlock() =>
        Assert.Equal(5555, GameLog.Parse("x [sc.game.telemetry.v1.GameTelemetryService]: 127.0.0.1:5555 [Insecure]")!.Port);

    [Fact]
    public void EndpointOfAnotherServiceDoesNotCount()
    {
        const string log = """
            [Notice] <Service Startup> Services started with:
               Endpoint '127.0.0.1:9999' Secured: False
               Service 'sc.other.v1.SomethingElse'
            [Notice] <Something> else
            """;
        Assert.Null(GameLog.Parse(log));
    }

    [Fact]
    public void NoServerInLog() => Assert.Null(GameLog.Parse("<…> [Notice] nothing\n"));

    [Fact]
    public void RunningChannelDetectedByExePath()
    {
        var root = @"C:\Program Files\Roberts Space Industries\StarCitizen";
        GameChannel Ch(string n) => new(n, $@"{root}\{n}", $@"{root}\{n}\Bin64\StarCitizen.exe", DateTime.UtcNow, 1, null);
        var channels = new[] { Ch("LIVE"), Ch("PTU"), Ch("HOTFIX") };

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("PTU", RunningGame.Detect(channels, [$@"{root.ToUpperInvariant()}\PTU\Bin64\StarCitizen.exe"])?.Name);
        }
        Assert.Null(RunningGame.Detect(channels, []));
        Assert.Null(RunningGame.Detect(channels, [@"D:\Other\StarCitizen.exe"]));
    }

    [Fact]
    public void RunningChannelLinuxPaths()
    {
        GameChannel Ch(string n) => new(n, $"/sc/{n}", $"/sc/{n}/Bin64/StarCitizen.exe", DateTime.UtcNow, 1, null);
        var channels = new[] { Ch("LIVE"), Ch("PTU") };
        Assert.Equal("LIVE", RunningGame.Detect(channels, ["/sc/LIVE/Bin64/StarCitizen.exe"])?.Name);
    }

    [Theory]
    [InlineData("-0", "0")]
    [InlineData("-0,0", "0,0")]
    [InlineData("-0.00", "0.00")]
    [InlineData("-0,1", "-0,1")]
    [InlineData("-12", "-12")]
    [InlineData("0", "0")]
    public void NoNegativeZero(string input, string expected) =>
        Assert.Equal(expected, UiCatalog.NoNegativeZero(input));
}

public class UserCfgTelemetryTests
{
    [Fact]
    public void LiveSwitchCountsAsOn() =>
        Assert.True(ScTelemetrie.Core.Channels.UserCfg.Parse("grpc.client.server.enabled = 1\ngrpc.client.server.address = 127.0.0.1:2942").TelemetryOn);

    [Fact]
    public void NoSwitchMeansOff() =>
        Assert.False(ScTelemetrie.Core.Channels.UserCfg.Parse("grpc.client.server.address = 127.0.0.1:2942").TelemetryOn);
}
