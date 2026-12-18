using System.Globalization;
using System.Text.RegularExpressions;

namespace ScTelemetrie.Core.Channels;

/// <summary>
/// Reads &lt;channel&gt;\USER.cfg (lines "cvar = value" or "cvar value") – read only, Starmetry never writes it.
/// Comment lines (";", "--", "#", "//") are skipped.
/// </summary>
public sealed class UserCfg
{
    public const string FileName = "USER.cfg";

    public const string TelemetryEnabled = "server.game.telemetry.enabled";
    public const string TriggerActionsEnabled = "server.game.telemetry.trigger.actions.enabled";
    public const string ServerPort = "grpc.client.server.port";       // PTU 5.0
    public const string ServerAddress = "grpc.client.server.address"; // LIVE 4.10
    public const string ServerEnabled = "grpc.client.server.enabled"; // LIVE 4.10 / HOTFIX: turns telemetry on
    /// <summary>
    /// 5.0 RC1 (PTU 13459838) and later [verified: help text in StarCitizen.exe]: clients send
    /// "authorization: Bearer &lt;passphrase&gt;", up to 128 characters. Empty while telemetry is on:
    /// the game generates one and saves it in the profile.
    /// </summary>
    public const string TelemetryPassphrase = "server.game.telemetry.passphrase";

    private readonly Dictionary<string, string> _values;

    public bool Exists { get; }
    public string Path { get; }
    public IReadOnlyDictionary<string, string> Values => _values;

    private UserCfg(string path, bool exists, Dictionary<string, string> values)
    {
        Path = path;
        Exists = exists;
        _values = values;
    }

    public static UserCfg Load(string channelDir)
    {
        var path = System.IO.Path.Combine(channelDir, FileName);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return new UserCfg(path, false, values);

        foreach (var raw in File.ReadAllLines(path))
            ParseLine(raw, values);
        return new UserCfg(path, true, values);
    }

    public static UserCfg Parse(string content)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in content.Split('\n'))
            ParseLine(raw, values);
        return new UserCfg("", true, values);
    }

    private static void ParseLine(string raw, Dictionary<string, string> values)
    {
        var line = raw.Trim();
        if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')
            || line.StartsWith("--", StringComparison.Ordinal) || line.StartsWith("//", StringComparison.Ordinal))
            return;

        string key, value;
        var eq = line.IndexOf('=');
        if (eq >= 0)
        {
            key = line[..eq].Trim();
            value = line[(eq + 1)..].Trim();
        }
        else
        {
            var sp = line.IndexOfAny([' ', '\t']);
            if (sp < 0) return;
            key = line[..sp].Trim();
            value = line[(sp + 1)..].Trim();
        }
        if (key.Length > 0) values[key] = value;
    }

    public string? Get(string key) => _values.TryGetValue(key, out var v) ? v : null;

    /// <summary>Passphrase from USER.cfg, null if missing or empty. Surrounding quotes are removed.</summary>
    public string? Passphrase => Get(TelemetryPassphrase) is { } v && v.Trim('"', '\'').Trim() is { Length: > 0 } t ? t : null;

    /// <summary>
    /// Telemetry turned on? PTU 5.0: server.game.telemetry.enabled;
    /// LIVE/HOTFIX 4.10: grpc.client.server.enabled (verified via Game.log).
    /// </summary>
    public bool TelemetryOn => IsOn(TelemetryEnabled) || IsOn(ServerEnabled);

    public bool IsOn(string key) => Get(key) is { } v && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase));

    /// <summary>Port from grpc.client.server.port or from grpc.client.server.address ("host:port").</summary>
    public int? Port
    {
        get
        {
            if (Get(ServerPort) is { } p && int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
                return port;
            if (Get(ServerAddress) is { } a)
            {
                var colon = a.LastIndexOf(':');
                if (colon >= 0 && int.TryParse(a[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ap))
                    return ap;
            }
            return null;
        }
    }
}

/// <summary>Read-only check of a channel: which telemetry settings are still off.</summary>
public sealed record ChannelSetupResult(
    string Channel,
    bool Telemetry5,
    IReadOnlyList<string> Missing,
    bool AttributesExists,
    string? Error = null)
{
    public bool Ok => Error is null && Missing.Count == 0;
}

/// <summary>
/// Checks whether telemetry is turned on in the game – READ ONLY.
/// Starmetry never changes game files: the licence forbids it ("Do not … change game files or game state directly",
/// Star Citizen Developer Terms §4, cig-oss/starcitizen-sdk LICENSE). The player turns telemetry on in the game
/// (Options › Comms, FOIP, VR &amp; Head Tracking) or edits USER.cfg himself.
/// Sources read: &lt;channel&gt;\USER.cfg and &lt;channel&gt;\user\client\0\Profiles\default\attributes.xml (game profile).
/// </summary>
public static partial class TelemetrySetup
{
    public static readonly string AttributesRelativePath = Path.Combine("user", "client", "0", "Profiles", "default", "attributes.xml");

    /// <summary>Profile attributes of the options [verified: NexusCorpSC/nexus-app PR #118, Alus attributes.xml 18.12.2026].</summary>
    public const string EnabledAttribute = "GameTelemetryEnabled";
    public const string ActionsAttribute = "GameTelemetryTriggerActions";
    /// <summary>[verified: Alus PTU attributes.xml 18.12.2026; StarDeck game_install.rs reads the same name].</summary>
    public const string PassphraseAttribute = "GameTelemetryPassphrase";

    /// <summary>Names of the in-game options, shown to the player when something is off [CIG SDK docs/telemetry-service.md].</summary>
    public const string OptionTelemetry = "Game Telemetry";
    public const string OptionActions = "Game Telemetry Actions";
    public const string OptionPassphrase = "Game Telemetry Passphrase";
    public const string OptionsPath = "Options › Comms, FOIP, VR & Head Tracking";

    [GeneratedRegex(@"^sc-alpha-(?<major>\d+)\.", RegexOptions.IgnoreCase)]
    private static partial Regex BranchMajor();

    /// <summary>
    /// Telemetry as in 5.0 (options menu, passphrase) or as in 4.x (LIVE/HOTFIX, grpc.client.server.* in USER.cfg)?
    /// The version from build_manifest.id decides [verified: LIVE "sc-alpha-4.10.0", HOTFIX "sc-alpha-4.10.0-hotfix",
    /// PTU "sc-alpha-5.0.0"]. Without a manifest, the channel name: PTU, EPTU, TECH-PREVIEW → 5.0 [guess].
    /// </summary>
    public static bool UsesTelemetry5(string channelName, BuildManifest? manifest)
    {
        if (manifest is not null && BranchMajor().Match(manifest.Branch) is { Success: true } m
            && int.TryParse(m.Groups["major"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var major))
            return major >= 5;
        var n = channelName.ToUpperInvariant();
        return n.StartsWith("PTU", StringComparison.Ordinal) || n.StartsWith("EPTU", StringComparison.Ordinal) || n.StartsWith("TECH", StringComparison.Ordinal);
    }

    /// <summary>
    /// 4.x has no telemetry options in the menu [guess: the options came with 5.0 RC1] – the player adds these lines
    /// to USER.cfg himself [verified: a working LIVE 4.10 USER.cfg].
    /// </summary>
    public static IReadOnlyList<string> ManualCfgLines4x =>
    [
        $"{UserCfg.ServerEnabled} = 1",
        $"{UserCfg.ServerAddress} = 127.0.0.1:{Settings.AppSettings.DefaultGamePort.ToString(CultureInfo.InvariantCulture)}",
    ];

    // ---------- Passphrase (5.0 RC1+) ----------

    /// <summary>Max. length the game accepts [verified: help text in StarCitizen.exe; CIG SDK auth.rs PASSPHRASE_MAX].</summary>
    public const int MaxPassphraseLength = 128;

    /// <summary>A passphrase can be sent as a header value: 1–128 characters, printable ASCII (space allowed).</summary>
    public static bool IsSendable(string? passphrase) =>
        passphrase is { Length: > 0 and <= MaxPassphraseLength } && passphrase.All(c => c >= 0x20 && c < 0x7F);

    /// <summary>
    /// Passphrase for the connection to this channel: USER.cfg first (the game takes that value at start and copies it
    /// into the profile [verified: attributes.xml after exit, 18.12.2026]); otherwise GameTelemetryPassphrase in the
    /// profile, then any attribute whose name contains "passphrase". Null if none is found.
    /// </summary>
    public static string? FindPassphrase(string channelDir)
    {
        try
        {
            if (UserCfg.Load(channelDir).Passphrase is { } p) return p;
            var attrs = ReadAttributes(channelDir);
            if (attrs is null) return null;
            if (attrs.TryGetValue(PassphraseAttribute, out var v) && v.Trim().Length > 0) return v.Trim();
            foreach (var (name, value) in attrs)
                if (name.Contains("passphrase", StringComparison.OrdinalIgnoreCase) && value.Trim().Length > 0)
                    return value.Trim();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    // ---------- attributes.xml (read only) ----------

    [GeneratedRegex(@"<Attr\s+name=""(?<n>[^""]+)""\s+value=""(?<v>[^""]*)""\s*/>")]
    private static partial Regex AttrRegex();

    /// <summary>All attributes of the text (values HTML-decoded).</summary>
    public static IReadOnlyDictionary<string, string> ParseAttributes(string content)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in AttrRegex().Matches(content))
            d[m.Groups["n"].Value] = System.Net.WebUtility.HtmlDecode(m.Groups["v"].Value);
        return d;
    }

    /// <summary>Attributes of the channel's game profile, null if the file does not exist yet (the game creates it on first start).</summary>
    public static IReadOnlyDictionary<string, string>? ReadAttributes(string channelDir)
    {
        var path = Path.Combine(channelDir, AttributesRelativePath);
        return File.Exists(path) ? ParseAttributes(File.ReadAllText(path)) : null;
    }

    // ---------- Check ----------

    /// <summary>
    /// Which options are still off. A key in USER.cfg wins over the profile, because the game applies USER.cfg
    /// at start [guess, consistent with the passphrase being copied from USER.cfg into the profile].
    /// 5.0: Game Telemetry, Game Telemetry Actions, passphrase. 4.x: grpc.client.server.enabled in USER.cfg.
    /// </summary>
    public static ChannelSetupResult Check(GameChannel channel) => Check(channel.Name, channel.Manifest, channel.Directory);

    public static ChannelSetupResult Check(string channelName, BuildManifest? manifest, string channelDir)
    {
        try
        {
            var cfg = UserCfg.Load(channelDir);
            var attrs = ReadAttributes(channelDir);
            var five = UsesTelemetry5(channelName, manifest);
            var missing = new List<string>();
            if (five)
            {
                if (!IsOn(cfg, attrs, UserCfg.TelemetryEnabled, EnabledAttribute)) missing.Add(OptionTelemetry);
                if (!IsOn(cfg, attrs, UserCfg.TriggerActionsEnabled, ActionsAttribute)) missing.Add(OptionActions);
                if (!IsSendable(FindPassphrase(channelDir))) missing.Add(OptionPassphrase);
            }
            else if (!cfg.IsOn(UserCfg.ServerEnabled))
            {
                missing.Add(UserCfg.ServerEnabled);
            }
            return new ChannelSetupResult(channelName, five, missing, attrs is not null);
        }
        catch (Exception e)
        {
            return new ChannelSetupResult(channelName, UsesTelemetry5(channelName, manifest), [], false, e.Message);
        }
    }

    private static bool IsOn(UserCfg cfg, IReadOnlyDictionary<string, string>? attrs, string cvar, string attribute)
    {
        if (cfg.Get(cvar) is not null) return cfg.IsOn(cvar);
        return attrs is not null && attrs.TryGetValue(attribute, out var v) && v.Trim() == "1";
    }
}
