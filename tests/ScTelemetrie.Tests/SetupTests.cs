using System.IO.Compression;
using System.Text;
using ScTelemetrie.Core.Channels;
using ScTelemetrie.Core.Install;
using ScTelemetrie.Core.Update;

namespace ScTelemetrie.Tests;

/// <summary>Finding the Star Citizen folder, turning on telemetry in USER.cfg/attributes.xml.</summary>
public class SetupTests
{
    private const string Rsi = @"C:\Program Files\Roberts Space Industries\StarCitizen";

    [Fact]
    public void LauncherLogGivesRoot()
    {
        // excerpt from a real launcher log.log, without personal data
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "rsilauncher-log.txt"));
        var roots = ScFolderFinder.RootsFromLauncherLog(lines);
        Assert.Equal([Rsi], roots);
    }

    [Fact]
    public void LauncherLogNewestFirst()
    {
        string[] lines =
        [
            """{ "t":"1", "[main][info] ": "[Launcher::launch] Launching Star Citizen LIVE from (D:\\Games\\StarCitizen\\LIVE)"  },""",
            """{ "t":"2", "[main][info] ": "[Pipeline] Installing Star Citizen PTU 5.0.0-ptu.1 at E:\\RSI\\StarCitizen (type: update, forceDP: false)"  },""",
            """{ "t":"3", "[main][info] ": "[Launcher::launch] Launching Star Citizen LIVE from (D:\\Games\\StarCitizen\\LIVE)"  },""",
            """{ "t":"4", "[main][info] ": "[API] request: https://example.invalid/x"  },""",
        ];
        Assert.Equal([@"D:\Games\StarCitizen", @"E:\RSI\StarCitizen"], ScFolderFinder.RootsFromLauncherLog(lines));
    }

    [Fact]
    public void RootFromRunningExe() =>
        Assert.Equal(Rsi, ScFolderFinder.RootFromExe(Rsi + @"\PTU\Bin64\StarCitizen.exe"));

    [Fact]
    public void ManualInputAcceptsRsiStarCitizenChannelAndBin64()
    {
        var tmp = Directory.CreateTempSubdirectory("sct-root-");
        try
        {
            var rsi = Path.Combine(tmp.FullName, "Roberts Space Industries");
            var root = Path.Combine(rsi, "StarCitizen");
            var bin = Path.Combine(root, "LIVE", "Bin64");
            Directory.CreateDirectory(bin);
            File.WriteAllText(Path.Combine(bin, "StarCitizen.exe"), "x");

            Assert.Equal(root, ScFolderFinder.NormalizeToRoot(root));
            Assert.Equal(root, ScFolderFinder.NormalizeToRoot(rsi));
            Assert.Equal(root, ScFolderFinder.NormalizeToRoot(Path.Combine(root, "LIVE")));
            Assert.Equal(root, ScFolderFinder.NormalizeToRoot(bin + Path.DirectorySeparatorChar));
            Assert.Null(ScFolderFinder.NormalizeToRoot(tmp.FullName));
            Assert.Null(ScFolderFinder.NormalizeToRoot("  "));
        }
        finally
        {
            tmp.Delete(true);
        }
    }

    [Fact]
    public void CfgKeysPerChannel()
    {
        Assert.Contains(TelemetrySetup.CfgKeysFor("PTU"), k => k.Key == UserCfg.TelemetryEnabled);
        Assert.Contains(TelemetrySetup.CfgKeysFor("LIVE"), k => k.Key == UserCfg.ServerAddress && k.Value == "127.0.0.1:2942");
        Assert.DoesNotContain(TelemetrySetup.CfgKeysFor("HOTFIX"), k => k.Key == UserCfg.TelemetryEnabled);
    }

    [Fact]
    public void VersionFromManifestDecides()
    {
        static BuildManifest M(string branch) => new(branch, "1", "x", "", "", "", "", "");
        Assert.False(TelemetrySetup.UsesTelemetry5("LIVE", M("sc-alpha-4.10.0")));
        Assert.False(TelemetrySetup.UsesTelemetry5("HOTFIX", M("sc-alpha-4.10.0-hotfix")));
        Assert.True(TelemetrySetup.UsesTelemetry5("PTU", M("sc-alpha-5.0.0")));
        Assert.True(TelemetrySetup.UsesTelemetry5("LIVE", M("sc-alpha-5.0.1")));  // 5.0 goes LIVE
        Assert.True(TelemetrySetup.UsesTelemetry5("PTU", null));
        Assert.False(TelemetrySetup.UsesTelemetry5("LIVE", null));
    }

    [Fact]
    public void CfgKeepsOtherLinesCommentsAndCrlf()
    {
        var before = "; my settings\r\nr_DisplayInfo = 2\r\ngrpc.client.server.enabled = 0\r\n-- grpc.client.server.address = 1.2.3.4:1\r\n";
        var (after, changed) = TelemetrySetup.ApplyCfg(before, TelemetrySetup.CfgKeysFor("LIVE"));
        Assert.Equal(
            "; my settings\r\nr_DisplayInfo = 2\r\ngrpc.client.server.enabled = 1\r\n-- grpc.client.server.address = 1.2.3.4:1\r\ngrpc.client.server.address = 127.0.0.1:2942\r\n",
            after);
        Assert.Equal([UserCfg.ServerEnabled, UserCfg.ServerAddress], changed);
        Assert.Empty(TelemetrySetup.MissingCfg(after, TelemetrySetup.CfgKeysFor("LIVE")));
    }

    [Fact]
    public void CfgAlreadyCorrectStaysByteIdentical()
    {
        // Alus PTU-USER.cfg (26.11.2026)
        var alu = "server.game.telemetry.enabled = 1\r\nserver.game.telemetry.trigger.actions.enabled = 1\r\ngrpc.client.server.port = 2942\r\ngrpc.client.server.enabled = 1\r\n";
        var (after, changed) = TelemetrySetup.ApplyCfg(alu, TelemetrySetup.CfgKeysFor("PTU"));
        Assert.Same(alu, after);
        Assert.Empty(changed);
    }

    [Fact]
    public void CfgCreatedFromNothing()
    {
        var (after, changed) = TelemetrySetup.ApplyCfg("", TelemetrySetup.CfgKeysFor("PTU"));
        Assert.Equal(4, changed.Count);
        Assert.EndsWith("grpc.client.server.port = 2942\r\n", after);
    }

    [Fact]
    public void CfgSpaceSeparatedAndCaseInsensitive()
    {
        var (after, _) = TelemetrySetup.ApplyCfg("GRPC.Client.Server.Enabled 0\n", [new(UserCfg.ServerEnabled, "1")]);
        Assert.Equal("grpc.client.server.enabled = 1\n", after);
    }

    private const string Attrs = "<Attributes Version=\"35\">\r\n <Attr name=\"ADSMouseSensitivity\" value=\"1\"/>\r\n <Attr name=\"GameTelemetryEnabled\" value=\"0\"/>\r\n</Attributes>\r\n";

    [Fact]
    public void AttributesSetAndInsertedKeepingFormat()
    {
        var (after, changed) = TelemetrySetup.ApplyAttributes(Attrs, TelemetrySetup.AttributeKeys);
        Assert.Equal(
            "<Attributes Version=\"35\">\r\n <Attr name=\"ADSMouseSensitivity\" value=\"1\"/>\r\n <Attr name=\"GameTelemetryEnabled\" value=\"1\"/>\r\n <Attr name=\"GameTelemetryTriggerActions\" value=\"1\"/>\r\n</Attributes>\r\n",
            after);
        Assert.Equal(["GameTelemetryEnabled", "GameTelemetryTriggerActions"], changed);
        Assert.Empty(TelemetrySetup.MissingAttributes(after, TelemetrySetup.AttributeKeys));
        var (again, none) = TelemetrySetup.ApplyAttributes(after, TelemetrySetup.AttributeKeys);
        Assert.Same(after, again);
        Assert.Empty(none);
    }

    [Fact]
    public void EnableWritesFilesWithBackupOnce()
    {
        var tmp = Directory.CreateTempSubdirectory("sct-chan-");
        try
        {
            var dir = Path.Combine(tmp.FullName, "PTU");
            Directory.CreateDirectory(Path.Combine(dir, "Bin64"));
            File.WriteAllText(Path.Combine(dir, "Bin64", "StarCitizen.exe"), "x");
            File.WriteAllText(Path.Combine(dir, "USER.cfg"), "r_DisplayInfo = 2\r\n");
            var attr = Path.Combine(dir, TelemetrySetup.AttributesRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(attr)!);
            File.WriteAllText(attr, Attrs);

            var channel = Assert.Single(ChannelScanner.Scan(tmp.FullName));
            Assert.False(TelemetrySetup.Check(channel).Ok);

            var r = TelemetrySetup.Enable(channel);
            Assert.True(r.Ok, r.Error);
            Assert.Equal("r_DisplayInfo = 2\r\n", File.ReadAllText(Path.Combine(dir, "USER.cfg.bak")));
            Assert.Equal(Attrs, File.ReadAllText(attr + ".bak"));

            // second time: nothing to do, the backup stays the original
            File.WriteAllText(Path.Combine(dir, "USER.cfg"), "grpc.client.server.enabled = 0\r\n");
            Assert.True(TelemetrySetup.Enable(channel).Ok);
            Assert.Equal("r_DisplayInfo = 2\r\n", File.ReadAllText(Path.Combine(dir, "USER.cfg.bak")));
        }
        finally
        {
            tmp.Delete(true);
        }
    }

    [Fact]
    public void EnableWithoutAttributesFileCreatesCfgOnly()
    {
        var tmp = Directory.CreateTempSubdirectory("sct-chan-");
        try
        {
            var dir = Path.Combine(tmp.FullName, "PTU");
            Directory.CreateDirectory(Path.Combine(dir, "Bin64"));
            File.WriteAllText(Path.Combine(dir, "Bin64", "StarCitizen.exe"), "x");
            var r = TelemetrySetup.Enable(Assert.Single(ChannelScanner.Scan(tmp.FullName)));
            Assert.True(r.Ok, r.Error);
            Assert.False(r.AttributesExists);
            Assert.True(File.Exists(Path.Combine(dir, "USER.cfg")));
            Assert.False(File.Exists(Path.Combine(dir, "USER.cfg.bak")));
        }
        finally
        {
            tmp.Delete(true);
        }
    }
}

public class SetupLiveTests
{
    [Fact]
    public void Live4LeavesAttributesAlone()
    {
        var tmp = Directory.CreateTempSubdirectory("sct-chan-");
        try
        {
            var dir = Path.Combine(tmp.FullName, "LIVE");
            Directory.CreateDirectory(Path.Combine(dir, "Bin64"));
            File.WriteAllText(Path.Combine(dir, "Bin64", "StarCitizen.exe"), "x");
            File.WriteAllText(Path.Combine(dir, "build_manifest.id"), """{ "Data": { "Branch": "sc-alpha-4.10.0", "RequestedP4ChangeNum": "13220821" } }""");
            var attr = Path.Combine(dir, TelemetrySetup.AttributesRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(attr)!);
            const string a = "<Attributes Version=\"35\">\r\n</Attributes>\r\n";
            File.WriteAllText(attr, a);

            var r = TelemetrySetup.Enable(Assert.Single(ChannelScanner.Scan(tmp.FullName)));
            Assert.True(r.Ok, r.Error);
            Assert.Equal(a, File.ReadAllText(attr));
            Assert.Equal("grpc.client.server.enabled = 1\r\ngrpc.client.server.address = 127.0.0.1:2942\r\n", File.ReadAllText(Path.Combine(dir, "USER.cfg")));
        }
        finally
        {
            tmp.Delete(true);
        }
    }
}

/// <summary>Testable parts of setup and uninstall.</summary>
public class InstallPlanTests
{
    [Fact]
    public void NewSettingsAndPortPick()
    {
        Assert.Equal(5090, InstallPlan.ReadPort(InstallPlan.NewSettings(5090), "HttpPort", 0));
        Assert.Equal(0, InstallPlan.ReadPort(InstallPlan.NewSettings(5090), "HttpsPort", 99));
        Assert.Equal(5092, InstallPlan.PickPort(5090, p => p >= 5092));
        Assert.Equal(5090, InstallPlan.PickPort(5090, _ => false)); // nothing free → default
        Assert.Equal(7000, InstallPlan.ReadPort(InstallPlan.WithHttpPort("""{"HttpsPort":5443}""", 7000), "HttpPort", 0));
        Assert.Equal(42, InstallPlan.ReadPort("broken", "HttpPort", 42));
    }

    [Fact]
    public void DataIsRecognised()
    {
        Assert.True(InstallPlan.IsData("settings.json"));
        Assert.True(InstallPlan.IsData(@"recordings\20261123-184924-PTU\frames.bin"));
        Assert.True(InstallPlan.IsData("schemas/ptu-13248297.desc"));
        Assert.False(InstallPlan.IsData("wwwroot/app.css"));
        Assert.False(InstallPlan.IsData("appsettings.json"));
        Assert.False(InstallPlan.IsData("Starmetry.exe"));
    }

    [Fact]
    public void PerUserFolder()
    {
        Assert.Equal(Path.Combine("L", "Programs", "Starmetry"), InstallPlan.InstallDirUnder("L"));
        Assert.StartsWith(@"Software\", InstallPlan.UninstallKey); // HKCU, not HKLM
    }

    [Fact]
    public void UninstallEntry()
    {
        var v = InstallPlan.UninstallValues("0.18.1", @"C:\Users\someone\AppData\Local\Programs\Starmetry", 80L * 1024 * 1024);
        Assert.Equal("Starmetry", v["DisplayName"]);
        Assert.Equal("0.18.1", v["DisplayVersion"]);
        Assert.EndsWith("Starmetry.exe\" --uninstall", (string)v["UninstallString"]);
        Assert.Equal(80 * 1024, v["EstimatedSize"]);
    }
}

/// <summary>Auto-update: signature, GitHub answer, ZIP check, start decision "only once".</summary>
public class UpdateTests
{
    private static readonly byte[] Data = Encoding.UTF8.GetBytes("Starmetry update package");

    [Fact]
    public void SignatureRoundTrip()
    {
        var (priv, pub) = ReleaseSigning.CreateKeyPair();
        var sig = ReleaseSigning.Sign(Data, priv);
        Assert.True(ReleaseSigning.Verify(Data, sig, pub));
        Assert.True(ReleaseSigning.Verify(Data, sig + "\n", pub)); // .sig file with a line ending
    }

    [Fact]
    public void SignatureRejectsChangedDataWrongKeyAndGarbage()
    {
        var (priv, pub) = ReleaseSigning.CreateKeyPair();
        var (_, otherPub) = ReleaseSigning.CreateKeyPair();
        var sig = ReleaseSigning.Sign(Data, priv);
        var changed = (byte[])Data.Clone();
        changed[0] ^= 1;
        Assert.False(ReleaseSigning.Verify(changed, sig, pub));
        Assert.False(ReleaseSigning.Verify(Data, sig, otherPub));
        Assert.False(ReleaseSigning.Verify(Data, "not base64 !", pub));
        Assert.False(ReleaseSigning.Verify(Data, Convert.ToBase64String(new byte[10]), pub));
    }

    [Fact]
    public void BuiltInPublicKeyIsP256()
    {
        using var ec = System.Security.Cryptography.ECDsa.Create();
        ec.ImportFromPem(UpdatePublicKey.Pem);
        Assert.Equal(256, ec.KeySize);
    }

    private const string ReleaseJson = """
        {
          "tag_name": "v0.19.1",
          "html_url": "https://github.com/TirolaBua/Starmetry/releases/tag/v0.19.1",
          "draft": false,
          "prerelease": false,
          "body": "What's new\n- something",
          "assets": [
            { "name": "Starmetry-Setup-0.19.1.exe", "browser_download_url": "https://example/setup.exe" },
            { "name": "Starmetry-0.19.1-win-x64.zip", "browser_download_url": "https://example/a.zip" },
            { "name": "Starmetry-0.19.1-win-x64.zip.sig", "browser_download_url": "https://example/a.zip.sig" }
          ]
        }
        """;

    [Fact]
    public void ParsesGitHubRelease()
    {
        var r = ReleaseInfo.Parse(ReleaseJson)!;
        Assert.Equal(new Version(0, 19, 1), r.Version);
        Assert.Equal("https://example/a.zip", r.ZipUrl);
        Assert.Equal("https://example/a.zip.sig", r.SigUrl);
        Assert.StartsWith("What's new", r.Notes);
        Assert.True(r.Installable);
    }

    [Fact]
    public void PrereleaseOrMissingSignatureIsNotInstallable()
    {
        Assert.False(ReleaseInfo.Parse(ReleaseJson.Replace("\"prerelease\": false", "\"prerelease\": true"))!.Installable);
        Assert.False(ReleaseInfo.Parse(ReleaseJson.Replace("win-x64.zip.sig\"", "win-x64.zip.asc\""))!.Installable);
        Assert.Null(ReleaseInfo.Parse("{\"tag_name\": \"nightly\"}"));
        Assert.Null(ReleaseInfo.Parse("not json"));
    }

    [Theory]
    [InlineData("0.19.1", "0.19.0", true)]
    [InlineData("0.19.0", "0.19.0", false)]
    [InlineData("0.19", "0.19.0", false)]
    [InlineData("0.18.9", "0.19.0", false)] // a local test build is newer → no notice
    [InlineData("1.0.0", "0.19.5", true)]
    public void VersionComparison(string candidate, string running, bool newer) =>
        Assert.Equal(newer, ReleaseInfo.IsNewer(ReleaseInfo.ParseVersion(candidate)!, ReleaseInfo.ParseVersion(running)!));

    private static MemoryStream Zip(params string[] names)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var n in names)
            {
                using var w = new StreamWriter(z.CreateEntry(n).Open());
                w.Write(n);
            }
        ms.Position = 0;
        return ms;
    }

    [Fact]
    public void ZipExtractsInsideTarget()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sct-zip-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var zip = Zip("Starmetry.exe", "wwwroot/app.css", "wwwroot/_framework/blazor.web.js");
            Assert.Equal(3, SafeZip.ExtractTo(zip, dir));
            Assert.True(File.Exists(Path.Combine(dir, "wwwroot", "_framework", "blazor.web.js")));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("../evil.exe")]
    [InlineData("wwwroot/../../evil.exe")]
    [InlineData("/etc/evil")]
    [InlineData("C:/Windows/evil.exe")]
    public void ZipRejectsUnsafePathsAndWritesNothing(string bad)
    {
        var dir = Path.Combine(Path.GetTempPath(), "sct-zip-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var zip = Zip("Starmetry.exe", bad);
            Assert.Throws<InvalidDataException>(() => SafeZip.ExtractTo(zip, dir));
            Assert.False(File.Exists(Path.Combine(dir, "Starmetry.exe")));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData(false, false, false, StartAction.Run)]
    [InlineData(false, true, true, StartAction.Run)]
    [InlineData(true, false, false, StartAction.ShowAlreadyRunning)]
    [InlineData(true, true, false, StartAction.ConsoleAlreadyRunning)]
    [InlineData(true, false, true, StartAction.QuietExit)]
    public void StartOnlyOnce(bool otherRunning, bool console, bool autostart, StartAction expected) =>
        Assert.Equal(expected, StartDecision.Decide(otherRunning, console, autostart));
}
