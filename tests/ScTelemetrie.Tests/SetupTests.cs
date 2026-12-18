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

    private static string MakePtu(DirectoryInfo tmp, string branch = "sc-alpha-5.0.0")
    {
        var dir = Path.Combine(tmp.FullName, "PTU");
        Directory.CreateDirectory(Path.Combine(dir, "Bin64"));
        File.WriteAllText(Path.Combine(dir, "Bin64", "StarCitizen.exe"), "x");
        File.WriteAllText(Path.Combine(dir, "build_manifest.id"), "{ \"Data\": { \"Branch\": \"" + branch + "\", \"RequestedP4ChangeNum\": \"13459838\" } }");
        return dir;
    }

    [Fact]
    public void Ptu5RepairsLeftover4xCfgAndAddsPassphrase()
    {
        var tmp = Directory.CreateTempSubdirectory("sct-chan-");
        try
        {
            var dir = MakePtu(tmp);
            // Alus PTU-USER.cfg on 18.12.2026: still the 4.x variant, game said "No services configured"
            File.WriteAllText(Path.Combine(dir, "USER.cfg"), "grpc.client.server.enabled = 1\r\ngrpc.client.server.address = 127.0.0.1:2942\r\n");
            var channel = Assert.Single(ChannelScanner.Scan(tmp.FullName));

            var before = TelemetrySetup.Check(channel);
            Assert.Contains(UserCfg.TelemetryEnabled, before.CfgMissing);
            Assert.Contains(UserCfg.TelemetryPassphrase, before.CfgMissing);
            Assert.Contains(UserCfg.ServerAddress + " (obsolete)", before.CfgMissing);

            var r = TelemetrySetup.Enable(channel);
            Assert.True(r.Ok, r.Error ?? string.Join(", ", r.CfgMissing));
            var cfg = UserCfg.Load(dir);
            Assert.Null(cfg.Get(UserCfg.ServerAddress));
            Assert.Equal("2942", cfg.Get(UserCfg.ServerPort));
            Assert.True(cfg.IsOn(UserCfg.TelemetryEnabled));
            var pass = cfg.Passphrase;
            Assert.True(TelemetrySetup.IsSendable(pass));
            Assert.Equal(pass, TelemetrySetup.FindPassphrase(dir));
            Assert.True(File.Exists(Path.Combine(dir, "USER.cfg.bak")));

            // second run keeps the passphrase and changes nothing
            var text = File.ReadAllText(Path.Combine(dir, "USER.cfg"));
            Assert.True(TelemetrySetup.Enable(channel).Ok);
            Assert.Equal(text, File.ReadAllText(Path.Combine(dir, "USER.cfg")));
        }
        finally
        {
            tmp.Delete(true);
        }
    }

    [Fact]
    public void OwnPassphraseIsKept()
    {
        var cfg = "server.game.telemetry.passphrase = my own pass phrase!\r\n";
        var keys = TelemetrySetup.CfgKeysWithPassphrase("PTU", null, cfg);
        Assert.Contains(keys, k => k.Key == UserCfg.TelemetryPassphrase && k.Value == "my own pass phrase!");
        Assert.DoesNotContain(TelemetrySetup.CfgKeysWithPassphrase("LIVE", null, ""), k => k.Key == UserCfg.TelemetryPassphrase);
        Assert.Empty(TelemetrySetup.ObsoleteCfgKeysFor("LIVE"));
    }

    [Fact]
    public void GeneratedPassphrasesAreSendableAndDifferent()
    {
        var a = TelemetrySetup.GeneratePassphrase();
        var b = TelemetrySetup.GeneratePassphrase();
        Assert.NotEqual(a, b);
        Assert.Matches("^starmetry(-[a-z0-9]{5}){4}$", a);
        Assert.True(TelemetrySetup.IsSendable(a));
        Assert.False(TelemetrySetup.IsSendable("tab\there"));
        Assert.False(TelemetrySetup.IsSendable("caf\u00e9"));
        Assert.False(TelemetrySetup.IsSendable(new string('a', 129)));
    }

    [Fact]
    public void PassphraseFallsBackToProfileAttribute()
    {
        var tmp = Directory.CreateTempSubdirectory("sct-chan-");
        try
        {
            var dir = MakePtu(tmp);
            Assert.Null(TelemetrySetup.FindPassphrase(dir));
            var attr = Path.Combine(dir, TelemetrySetup.AttributesRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(attr)!);
            File.WriteAllText(attr, "<Attributes Version=\"35\">\r\n <Attr name=\"GameTelemetryPassphrase\" value=\"amber-river-stone\"/>\r\n</Attributes>\r\n");
            Assert.Equal("amber-river-stone", TelemetrySetup.FindPassphrase(dir));
            File.WriteAllText(Path.Combine(dir, "USER.cfg"), "server.game.telemetry.passphrase = from-cfg\r\n");
            Assert.Equal("from-cfg", TelemetrySetup.FindPassphrase(dir));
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
    public void ProgramAndDataFolders()
    {
        Assert.Equal(Path.Combine("L", "Programs", "Starmetry"), InstallPlan.InstallDirUnder("L"));
        Assert.Equal(Path.Combine("L", "Starmetry"), AppPaths.DataDirUnder("L"));
    }

    [Fact]
    public void DataFolderChoice()
    {
        // installed on Windows → %LOCALAPPDATA%\Starmetry, not next to the exe
        Assert.Equal(Path.Combine("L", "Starmetry"), AppPaths.Resolve("exe", true, false, null, "L").DataDir);
        // Linux smoke test and Development → folder of the exe, as before
        Assert.Equal("exe", AppPaths.Resolve("exe", false, false, null, "L").DataDir);
        Assert.Equal("exe", AppPaths.Resolve("exe", true, true, null, "L").DataDir);
        // STARMETRY_DATA_DIR wins
        Assert.Equal("x", AppPaths.Resolve("exe", true, false, "x", "L").DataDir);
        var p = new AppPaths("D");
        Assert.Equal(Path.Combine("D", "settings.json"), p.SettingsFile);
        Assert.Equal(Path.Combine("D", "recordings"), p.RecordingsDir);
        Assert.Equal(Path.Combine("D", "download"), p.DownloadDir);
        Assert.Equal("D", p.CertDir);
    }

    private static string TempDir() => Path.Combine(Path.GetTempPath(), "sct-data-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void LegacyDataIsCopiedOnce()
    {
        var legacy = TempDir();
        var data = TempDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(legacy, "recordings", "20261123-184924-PTU"));
            Directory.CreateDirectory(Path.Combine(legacy, "wwwroot"));
            File.WriteAllText(Path.Combine(legacy, "settings.json"), """{"HttpPort":5091}""");
            File.WriteAllText(Path.Combine(legacy, "https.pfx"), "pfx");
            File.WriteAllText(Path.Combine(legacy, "recordings", "20261123-184924-PTU", "frames.bin"), "f");
            File.WriteAllText(Path.Combine(legacy, "wwwroot", "app.css"), "css");
            File.WriteAllText(Path.Combine(legacy, "Starmetry.exe"), "exe");

            var copied = LegacyData.CopyIfNeeded(legacy, data);
            Assert.Contains("settings.json", copied);
            Assert.Contains("https.pfx", copied);
            Assert.Equal("""{"HttpPort":5091}""", File.ReadAllText(Path.Combine(data, "settings.json")));
            Assert.True(File.Exists(Path.Combine(data, "recordings", "20261123-184924-PTU", "frames.bin")));
            Assert.False(File.Exists(Path.Combine(data, "Starmetry.exe")));     // program files stay
            Assert.False(Directory.Exists(Path.Combine(data, "wwwroot")));
            Assert.True(File.Exists(Path.Combine(legacy, "settings.json")));    // copied, not moved

            // second start: settings.json exists → nothing happens
            File.WriteAllText(Path.Combine(legacy, "settings.json"), """{"HttpPort":1}""");
            Assert.Empty(LegacyData.CopyIfNeeded(legacy, data));
            Assert.Equal("""{"HttpPort":5091}""", File.ReadAllText(Path.Combine(data, "settings.json")));
        }
        finally
        {
            if (Directory.Exists(legacy)) Directory.Delete(legacy, true);
            if (Directory.Exists(data)) Directory.Delete(data, true);
        }
    }

    [Fact]
    public void NoLegacyDataNothingToCopy()
    {
        var legacy = TempDir();
        var data = TempDir();
        Assert.Empty(LegacyData.CopyIfNeeded(legacy, data));
        Assert.False(Directory.Exists(data));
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
            { "name": "Starmetry-Setup-0.19.1.exe.sig", "browser_download_url": "https://example/setup.exe.sig" },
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
        Assert.Equal("https://example/setup.exe", r.SetupUrl);
        Assert.Equal("https://example/setup.exe.sig", r.SigUrl);
        Assert.StartsWith("What's new", r.Notes);
        Assert.True(r.Installable);
    }

    [Fact]
    public void PrereleaseOrMissingSignatureIsNotInstallable()
    {
        Assert.False(ReleaseInfo.Parse(ReleaseJson.Replace("\"prerelease\": false", "\"prerelease\": true"))!.Installable);
        Assert.False(ReleaseInfo.Parse(ReleaseJson.Replace("Setup-0.19.1.exe.sig\"", "Setup-0.19.1.exe.asc\""))!.Installable);
        // a release of 0.21 and older (only the ZIP for the old self-update) is not offered
        Assert.False(ReleaseInfo.Parse(ReleaseJson.Replace("Starmetry-Setup-0.19.1.exe\"", "other.exe\""))!.Installable);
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

    [Fact]
    public void SetupRunsVisibleWithoutQuestions()
    {
        var args = UpdateInstall.Arguments(@"C:\Users\x\AppData\Local\Starmetry\logs\setup-0.22.1.log");
        Assert.Equal("/SILENT", UpdateInstall.Mode); // progress window, no questions (Alu, 04.12.2026)
        Assert.StartsWith("/SILENT /SUPPRESSMSGBOXES /NORESTART ", args);
        Assert.EndsWith("/LOG=\"C:\\Users\\x\\AppData\\Local\\Starmetry\\logs\\setup-0.22.1.log\"", args);
        Assert.Equal("Starmetry-Setup-0.22.1.exe", ReleaseInfo.SetupName(new Version(0, 22, 1)));
        Assert.Equal("Starmetry-Setup-0.22.1.exe.sig", ReleaseInfo.SigName(new Version(0, 22, 1)));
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
