using System.IO.Compression;
using System.Text;
using ScTelemetrie.Core.Channels;
using ScTelemetrie.Core.Install;
using ScTelemetrie.Core.Update;

namespace ScTelemetrie.Tests;

/// <summary>Finding the Star Citizen folder.</summary>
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
    public void PassphraseSendable()
    {
        Assert.True(TelemetrySetup.IsSendable("my own pass phrase!"));
        Assert.False(TelemetrySetup.IsSendable("tab\there"));
        Assert.False(TelemetrySetup.IsSendable("caf\u00e9"));
        Assert.False(TelemetrySetup.IsSendable(new string('a', 129)));
        Assert.False(TelemetrySetup.IsSendable(""));
    }

    [Fact]
    public void AttributesAreParsedAndDecoded()
    {
        var a = TelemetrySetup.ParseAttributes("<Attributes Version=\"35\">\r\n <Attr name=\"GameTelemetryPassphrase\" value=\"pilot&amp;vanguard\"/>\r\n</Attributes>\r\n");
        Assert.Equal("pilot&vanguard", a[TelemetrySetup.PassphraseAttribute]);
    }
}

/// <summary>Read-only check of the game settings (Starmetry never writes game files – licence §4).</summary>
public class SetupLiveTests
{
    private static string MakeChannel(DirectoryInfo tmp, string name, string branch)
    {
        var dir = Path.Combine(tmp.FullName, name);
        Directory.CreateDirectory(Path.Combine(dir, "Bin64"));
        File.WriteAllText(Path.Combine(dir, "Bin64", "StarCitizen.exe"), "x");
        File.WriteAllText(Path.Combine(dir, "build_manifest.id"), "{ \"Data\": { \"Branch\": \"" + branch + "\", \"RequestedP4ChangeNum\": \"13461600\" } }");
        return dir;
    }

    private static string MakePtu(DirectoryInfo tmp) => MakeChannel(tmp, "PTU", "sc-alpha-5.0.0");

    private static void WriteAttrs(string dir, string attrs)
    {
        var path = Path.Combine(dir, TelemetrySetup.AttributesRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "<Attributes Version=\"35\">\r\n" + attrs + "</Attributes>\r\n");
    }

    private static Dictionary<string, string> Snapshot(DirectoryInfo tmp) =>
        Directory.GetFiles(tmp.FullName, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, f => File.ReadAllText(f));

    [Fact]
    public void Ptu5OptionsFromProfile()
    {
        var tmp = Directory.CreateTempSubdirectory("sct-chan-");
        try
        {
            var dir = MakePtu(tmp);
            var channel = Assert.Single(ChannelScanner.Scan(tmp.FullName));

            var none = TelemetrySetup.Check(channel);
            Assert.True(none.Telemetry5);
            Assert.False(none.AttributesExists);
            Assert.Equal([TelemetrySetup.OptionTelemetry, TelemetrySetup.OptionActions, TelemetrySetup.OptionPassphrase], none.Missing);

            // as the game writes it after "Game Telemetry = Yes" (names: Alus attributes.xml 18.12.2026)
            WriteAttrs(dir, " <Attr name=\"GameTelemetryEnabled\" value=\"1\"/>\r\n <Attr name=\"GameTelemetryPassphrase\" value=\"amber-river-stone\"/>\r\n");
            Assert.Equal([TelemetrySetup.OptionActions], TelemetrySetup.Check(channel).Missing);

            WriteAttrs(dir, " <Attr name=\"GameTelemetryEnabled\" value=\"1\"/>\r\n <Attr name=\"GameTelemetryTriggerActions\" value=\"1\"/>\r\n <Attr name=\"GameTelemetryPassphrase\" value=\"amber-river-stone\"/>\r\n");
            Assert.True(TelemetrySetup.Check(channel).Ok);
        }
        finally
        {
            tmp.Delete(true);
        }
    }

    [Fact]
    public void UserCfgWinsOverProfile()
    {
        var tmp = Directory.CreateTempSubdirectory("sct-chan-");
        try
        {
            var dir = MakePtu(tmp);
            WriteAttrs(dir, " <Attr name=\"GameTelemetryEnabled\" value=\"1\"/>\r\n <Attr name=\"GameTelemetryTriggerActions\" value=\"1\"/>\r\n");
            File.WriteAllText(Path.Combine(dir, "USER.cfg"), "server.game.telemetry.enabled = 0\r\nserver.game.telemetry.passphrase = from-cfg\r\n");
            var r = TelemetrySetup.Check(Assert.Single(ChannelScanner.Scan(tmp.FullName)));
            Assert.Equal([TelemetrySetup.OptionTelemetry], r.Missing);

            // Alus PTU USER.cfg since 18.12.2026: everything set by hand
            File.WriteAllText(Path.Combine(dir, "USER.cfg"), "server.game.telemetry.enabled = 1\r\nserver.game.telemetry.trigger.actions.enabled = 1\r\nserver.game.telemetry.passphrase = from-cfg\r\n");
            Assert.True(TelemetrySetup.Check(Assert.Single(ChannelScanner.Scan(tmp.FullName))).Ok);
        }
        finally
        {
            tmp.Delete(true);
        }
    }

    [Fact]
    public void Live4NeedsServerEnabledInUserCfg()
    {
        var tmp = Directory.CreateTempSubdirectory("sct-chan-");
        try
        {
            var dir = MakeChannel(tmp, "LIVE", "sc-alpha-4.10.0");
            var channel = Assert.Single(ChannelScanner.Scan(tmp.FullName));
            var r = TelemetrySetup.Check(channel);
            Assert.False(r.Telemetry5);
            Assert.Equal([UserCfg.ServerEnabled], r.Missing);

            File.WriteAllText(Path.Combine(dir, "USER.cfg"), string.Join("\r\n", TelemetrySetup.ManualCfgLines4x) + "\r\n");
            Assert.True(TelemetrySetup.Check(channel).Ok);
            Assert.Equal(2942, UserCfg.Load(dir).Port);
        }
        finally
        {
            tmp.Delete(true);
        }
    }

    [Fact]
    public void CheckNeverWritesGameFiles()
    {
        var tmp = Directory.CreateTempSubdirectory("sct-chan-");
        try
        {
            var dir = MakePtu(tmp);
            File.WriteAllText(Path.Combine(dir, "USER.cfg"), "r_DisplayInfo = 2\r\n");
            WriteAttrs(dir, " <Attr name=\"GameTelemetryEnabled\" value=\"0\"/>\r\n");
            MakeChannel(tmp, "LIVE", "sc-alpha-4.10.0");
            var before = Snapshot(tmp);
            foreach (var c in ChannelScanner.Scan(tmp.FullName))
            {
                TelemetrySetup.Check(c);
                TelemetrySetup.FindPassphrase(c.Directory);
            }
            Assert.Equal(before, Snapshot(tmp));
        }
        finally
        {
            tmp.Delete(true);
        }
    }

    [Fact]
    public void PassphraseFallsBackToProfileAttribute()
    {
        var tmp = Directory.CreateTempSubdirectory("sct-chan-");
        try
        {
            var dir = MakePtu(tmp);
            Assert.Null(TelemetrySetup.FindPassphrase(dir));
            WriteAttrs(dir, " <Attr name=\"GameTelemetryPassphrase\" value=\"amber-river-stone\"/>\r\n");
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
