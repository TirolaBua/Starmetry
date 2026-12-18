using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Text;

namespace ScTelemetrie.Core.Channels;

/// <summary>
/// Reads &lt;channel&gt;\USER.cfg (lines "cvar = value" or "cvar value").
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

/// <summary>Result for a channel: what is missing or what was written.</summary>
public sealed record ChannelSetupResult(
    string Channel,
    IReadOnlyList<string> CfgMissing,
    bool AttributesExists,
    IReadOnlyList<string> AttributesMissing,
    string? Error = null)
{
    public bool Ok => Error is null && CfgMissing.Count == 0 && AttributesMissing.Count == 0;
}

/// <summary>
/// Turns on telemetry in the game:
/// &lt;channel&gt;\USER.cfg and &lt;channel&gt;\user\client\0\Profiles\default\attributes.xml.
/// Only the required keys are set; all other lines, comments and line endings stay as they are.
/// Before the first change a backup is made (USER.cfg.bak or attributes.xml.bak), which is never overwritten.
/// </summary>
public static partial class TelemetrySetup
{
    public static readonly string AttributesRelativePath = Path.Combine("user", "client", "0", "Profiles", "default", "attributes.xml");

    [GeneratedRegex(@"^sc-alpha-(?<major>\d+)\.", RegexOptions.IgnoreCase)]
    private static partial Regex BranchMajor();

    /// <summary>
    /// Telemetry as in 5.0 (PTU, server.game.telemetry.* + attributes.xml) or as in 4.x (LIVE/HOTFIX, grpc.client.server.address)?
    /// The version from build_manifest.id decides [verified: LIVE "sc-alpha-4.10.0", HOTFIX "sc-alpha-4.10.0-hotfix",
    /// PTU "sc-alpha-5.0.0"]. Without a manifest, the channel name: PTU, EPTU, TECH-PREVIEW → 5.0 [guess].
    /// </summary>
    public static bool UsesTelemetry5(string channelName, BuildManifest? manifest)
    {
        if (manifest is not null && BranchMajor().Match(manifest.Branch) is { Success: true } m
            && int.TryParse(m.Groups["major"].Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var major))
            return major >= 5;
        var n = channelName.ToUpperInvariant();
        return n.StartsWith("PTU", StringComparison.Ordinal) || n.StartsWith("EPTU", StringComparison.Ordinal) || n.StartsWith("TECH", StringComparison.Ordinal);
    }

    public static IReadOnlyList<KeyValuePair<string, string>> CfgKeysFor(GameChannel c) => CfgKeysFor(c.Name, c.Manifest);

    /// <summary>
    /// Keys per channel [verified: a working USER.cfg]:
    /// 5.0 via server.game.telemetry.* and port, 4.x via grpc.client.server.enabled/address.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> CfgKeysFor(string channelName, BuildManifest? manifest = null)
    {
        return UsesTelemetry5(channelName, manifest)
            ?
            [
                new(UserCfg.TelemetryEnabled, "1"),
                new(UserCfg.TriggerActionsEnabled, "1"),
                new(UserCfg.ServerEnabled, "1"),
                new(UserCfg.ServerPort, Settings.AppSettings.DefaultGamePort.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ]
            :
            [
                new(UserCfg.ServerEnabled, "1"),
                new(UserCfg.ServerAddress, "127.0.0.1:" + Settings.AppSettings.DefaultGamePort.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ];
    }

    /// <summary>
    /// [verified: NexusCorpSC/nexus-app PR #118 and a working PTU attributes.xml] Only for 5.0 – LIVE 4.10 works without these attributes.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> AttributeKeysFor(GameChannel c) =>
        UsesTelemetry5(c.Name, c.Manifest) ? AttributeKeys : [];

    public static readonly IReadOnlyList<KeyValuePair<string, string>> AttributeKeys =
    [
        new("GameTelemetryEnabled", "1"),
        new("GameTelemetryTriggerActions", "1"),
    ];

    // ---------- Passphrase (5.0 RC1+) ----------

    /// <summary>Max. length the game accepts [verified: help text in StarCitizen.exe].</summary>
    public const int MaxPassphraseLength = 128;

    /// <summary>
    /// New random passphrase: "starmetry-" + 4 groups of 5 characters (a-z, 0-9).
    /// Only printable ASCII, so it is valid in an HTTP/2 header [verified: the game's own check rejects tabs and non-ASCII].
    /// </summary>
    public static string GeneratePassphrase()
    {
        const string alphabet = "abcdefghijkmnpqrstuvwxyz23456789";
        var groups = Enumerable.Range(0, 4).Select(_ => new string(Enumerable.Range(0, 5)
            .Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray()));
        return "starmetry-" + string.Join('-', groups);
    }

    /// <summary>A passphrase can be sent as a header value: 1–128 characters, printable ASCII (space allowed).</summary>
    public static bool IsSendable(string? passphrase) =>
        passphrase is { Length: > 0 and <= MaxPassphraseLength } && passphrase.All(c => c >= 0x20 && c < 0x7F);

    /// <summary>
    /// Passphrase for the connection to this channel: USER.cfg first; otherwise an attribute in attributes.xml
    /// whose name contains "passphrase" [guess: the game saves its generated one "in the profile",
    /// attribute name not known]. Null if none is found.
    /// </summary>
    public static string? FindPassphrase(string channelDir)
    {
        try
        {
            if (UserCfg.Load(channelDir).Passphrase is { } p) return p;
            var attrPath = Path.Combine(channelDir, AttributesRelativePath);
            if (!File.Exists(attrPath)) return null;
            foreach (Match m in AttrRegex().Matches(File.ReadAllText(attrPath)))
            {
                if (m.Groups["n"].Value.Contains("passphrase", StringComparison.OrdinalIgnoreCase) && m.Groups["v"].Value.Length > 0)
                    return System.Net.WebUtility.HtmlDecode(m.Groups["v"].Value);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Keys that are wrong in this generation and are removed: 5.0 no longer knows grpc.client.server.address [verified: StarCitizen.exe 13459838].</summary>
    public static IReadOnlyList<string> ObsoleteCfgKeysFor(string channelName, BuildManifest? manifest = null) =>
        UsesTelemetry5(channelName, manifest) ? [UserCfg.ServerAddress] : [];

    /// <summary>
    /// All wanted USER.cfg keys including the passphrase (5.0 only). An existing passphrase is kept;
    /// otherwise a new one is generated.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> CfgKeysWithPassphrase(string channelName, BuildManifest? manifest, string cfgContent)
    {
        var keys = CfgKeysFor(channelName, manifest).ToList();
        if (UsesTelemetry5(channelName, manifest))
            keys.Add(new(UserCfg.TelemetryPassphrase, UserCfg.Parse(cfgContent).Passphrase ?? GeneratePassphrase()));
        return keys;
    }

    // ---------- USER.cfg ----------

    /// <summary>Sets the keys in the text. Returns the new text and the changed keys.</summary>
    public static (string Content, IReadOnlyList<string> Changed) ApplyCfg(string content, IReadOnlyList<KeyValuePair<string, string>> wanted,
        IReadOnlyCollection<string>? remove = null)
    {
        var nl = content.Contains("\r\n", StringComparison.Ordinal) || content.Length == 0 ? "\r\n" : "\n";
        var lines = content.Length == 0 ? new List<string>() : content.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var endsWithNewline = content.EndsWith('\n');
        if (endsWithNewline) lines.RemoveAt(lines.Count - 1);

        var changed = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < lines.Count; i++)
        {
            if (ParseCfgLine(lines[i]) is not { } kv) continue;
            if (remove is not null && remove.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                lines.RemoveAt(i--);
                if (!changed.Contains(kv.Key)) changed.Add(kv.Key);
                continue;
            }
            var w = wanted.FirstOrDefault(x => string.Equals(x.Key, kv.Key, StringComparison.OrdinalIgnoreCase));
            if (w.Key is null) continue;
            seen.Add(w.Key);
            if (kv.Value == w.Value) continue;
            lines[i] = $"{w.Key} = {w.Value}";
            if (!changed.Contains(w.Key)) changed.Add(w.Key);
        }
        foreach (var w in wanted.Where(w => !seen.Contains(w.Key)))
        {
            lines.Add($"{w.Key} = {w.Value}");
            changed.Add(w.Key);
        }
        if (changed.Count == 0) return (content, changed);
        return (string.Join(nl, lines) + nl, changed);
    }

    /// <summary>Which keys are missing or have a different value.</summary>
    public static IReadOnlyList<string> MissingCfg(string content, IReadOnlyList<KeyValuePair<string, string>> wanted)
    {
        var cfg = UserCfg.Parse(content);
        return wanted.Where(w => cfg.Get(w.Key) != w.Value).Select(w => w.Key).ToList();
    }

    /// <summary>
    /// Like <see cref="MissingCfg(string, IReadOnlyList{KeyValuePair{string, string}})"/> for a channel:
    /// in 5.0 also a missing/empty passphrase and leftover 4.x keys count.
    /// </summary>
    public static IReadOnlyList<string> MissingCfg(string content, string channelName, BuildManifest? manifest)
    {
        var missing = MissingCfg(content, CfgKeysFor(channelName, manifest)).ToList();
        if (!UsesTelemetry5(channelName, manifest)) return missing;
        var cfg = UserCfg.Parse(content);
        if (cfg.Passphrase is null) missing.Add(UserCfg.TelemetryPassphrase);
        missing.AddRange(ObsoleteCfgKeysFor(channelName, manifest).Where(k => cfg.Get(k) is not null).Select(k => k + " (obsolete)"));
        return missing;
    }

    private static KeyValuePair<string, string>? ParseCfgLine(string raw)
    {
        // same rules as UserCfg: skip comments, "key = value" or "key value"
        var line = raw.Trim();
        if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')
            || line.StartsWith("--", StringComparison.Ordinal) || line.StartsWith("//", StringComparison.Ordinal))
            return null;
        var eq = line.IndexOf('=');
        if (eq >= 0) return new(line[..eq].Trim(), line[(eq + 1)..].Trim());
        var sp = line.IndexOfAny([' ', '\t']);
        return sp < 0 ? null : new(line[..sp].Trim(), line[(sp + 1)..].Trim());
    }

    // ---------- attributes.xml ----------

    [GeneratedRegex(@"<Attr\s+name=""(?<n>[^""]+)""\s+value=""(?<v>[^""]*)""\s*/>")]
    private static partial Regex AttrRegex();

    /// <summary>Sets the attributes in the text without touching the rest of the formatting. Missing ones go before &lt;/Attributes&gt;.</summary>
    public static (string Content, IReadOnlyList<string> Changed) ApplyAttributes(string content, IReadOnlyList<KeyValuePair<string, string>> wanted)
    {
        var changed = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = AttrRegex().Replace(content, m =>
        {
            var name = m.Groups["n"].Value;
            var w = wanted.FirstOrDefault(x => x.Key == name);
            if (w.Key is null) return m.Value;
            seen.Add(name);
            if (m.Groups["v"].Value == w.Value) return m.Value;
            changed.Add(name);
            return $"<Attr name=\"{name}\" value=\"{w.Value}\"/>";
        });

        var missing = wanted.Where(w => !seen.Contains(w.Key)).ToList();
        if (missing.Count > 0)
        {
            var close = result.LastIndexOf("</Attributes>", StringComparison.Ordinal);
            if (close < 0) throw new InvalidDataException("attributes.xml has no </Attributes>.");
            var nl = result.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var sb = new StringBuilder();
            foreach (var w in missing)
            {
                sb.Append($" <Attr name=\"{w.Key}\" value=\"{w.Value}\"/>").Append(nl);
                changed.Add(w.Key);
            }
            // before </Attributes>, at the start of the line
            var lineStart = result.LastIndexOf('\n', Math.Max(close - 1, 0)) + 1;
            var insertAt = result[lineStart..close].Trim().Length == 0 ? lineStart : close;
            result = result.Insert(insertAt, sb.ToString());
        }
        return (changed.Count == 0 ? content : result, changed);
    }

    public static IReadOnlyList<string> MissingAttributes(string content, IReadOnlyList<KeyValuePair<string, string>> wanted)
    {
        var have = AttrRegex().Matches(content).ToDictionary(m => m.Groups["n"].Value, m => m.Groups["v"].Value, StringComparer.Ordinal);
        return wanted.Where(w => !have.TryGetValue(w.Key, out var v) || v != w.Value).Select(w => w.Key).ToList();
    }

    // ---------- Files ----------

    /// <summary>Checks a channel without writing.</summary>
    public static ChannelSetupResult Check(GameChannel channel)
    {
        try
        {
            var cfgPath = Path.Combine(channel.Directory, UserCfg.FileName);
            var cfg = File.Exists(cfgPath) ? File.ReadAllText(cfgPath) : "";
            var attrPath = Path.Combine(channel.Directory, AttributesRelativePath);
            var attrExists = File.Exists(attrPath);
            var attrKeys = AttributeKeysFor(channel);
            return new ChannelSetupResult(channel.Name,
                MissingCfg(cfg, channel.Name, channel.Manifest),
                attrExists,
                attrExists && attrKeys.Count > 0 ? MissingAttributes(File.ReadAllText(attrPath), attrKeys) : []);
        }
        catch (Exception e)
        {
            return new ChannelSetupResult(channel.Name, [], false, [], e.Message);
        }
    }

    /// <summary>
    /// Writes USER.cfg (created if missing) and attributes.xml (only if present – the game creates that file
    /// on its first start). Then returns the check result.
    /// </summary>
    public static ChannelSetupResult Enable(GameChannel channel)
    {
        try
        {
            var cfgPath = Path.Combine(channel.Directory, UserCfg.FileName);
            var cfgExists = File.Exists(cfgPath);
            var cfg = cfgExists ? File.ReadAllText(cfgPath) : "";
            var (newCfg, cfgChanged) = ApplyCfg(cfg, CfgKeysWithPassphrase(channel.Name, channel.Manifest, cfg),
                ObsoleteCfgKeysFor(channel.Name, channel.Manifest));
            if (cfgChanged.Count > 0) WriteWithBackup(cfgPath, cfgExists, newCfg);

            var attrPath = Path.Combine(channel.Directory, AttributesRelativePath);
            var attrKeys = AttributeKeysFor(channel);
            if (attrKeys.Count > 0 && File.Exists(attrPath))
            {
                var attr = File.ReadAllText(attrPath);
                var (newAttr, attrChanged) = ApplyAttributes(attr, attrKeys);
                if (attrChanged.Count > 0) WriteWithBackup(attrPath, true, newAttr);
            }
        }
        catch (Exception e)
        {
            return new ChannelSetupResult(channel.Name, [], false, [], e.Message);
        }
        return Check(channel);
    }

    private static void WriteWithBackup(string path, bool exists, string content)
    {
        var bak = path + ".bak";
        if (exists && !File.Exists(bak)) File.Copy(path, bak);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}
