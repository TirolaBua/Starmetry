using System.Text.Json;

namespace ScTelemetrie.Core.Channels;

/// <summary>An installed channel (LIVE, PTU, HOTFIX …) below the Star Citizen root folder.</summary>
public sealed record GameChannel(
    string Name,
    string Directory,
    string ExePath,
    DateTime ExeLastWriteUtc,
    long ExeSize,
    BuildManifest? Manifest)
{
    /// <summary>
    /// Stable key for the schema cache. Changes as soon as a new build is installed.
    /// Without a manifest, size + modification date of the exe are used instead.
    /// </summary>
    public string BuildKey
    {
        get
        {
            var name = Sanitize(Name.ToLowerInvariant());
            if (Manifest is { ChangeNum.Length: > 0 } m)
            {
                var id = m.BuildId.Length >= 8 ? m.BuildId[..8] : m.BuildId;
                return $"{name}-{Sanitize(m.ChangeNum)}-{Sanitize(id)}";
            }
            return $"{name}-x{ExeSize:x}-{ExeLastWriteUtc:yyyyMMddHHmmss}";
        }
    }

    public UserCfg LoadUserCfg() => UserCfg.Load(Directory);

    private static string Sanitize(string s) =>
        new(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
}

/// <summary>
/// Content of &lt;channel&gt;\build_manifest.id (JSON, root object "Data").
/// The field <see cref="Version"/> is unreliable (HOTFIX reports e.g. "1.0.191.55227");
/// <see cref="Branch"/> + <see cref="ChangeNum"/> serve as the build identifier.
/// </summary>
public sealed record BuildManifest(
    string Branch,
    string ChangeNum,
    string BuildId,
    string Version,
    string BuildDate,
    string BuildTime,
    string Tag,
    string ShelvedChange)
{
    public const string FileName = "build_manifest.id";

    public static BuildManifest? TryLoad(string channelDir)
    {
        var path = Path.Combine(channelDir, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            return Parse(stream);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static BuildManifest Parse(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var data = doc.RootElement.TryGetProperty("Data", out var d) ? d : doc.RootElement;
        string S(string name) => data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";
        return new BuildManifest(
            Branch: S("Branch"),
            ChangeNum: S("RequestedP4ChangeNum"),
            BuildId: S("BuildId"),
            Version: S("Version"),
            BuildDate: S("BuildDateStamp"),
            BuildTime: S("BuildTimeStamp"),
            Tag: S("Tag"),
            ShelvedChange: S("Shelved_Change"));
    }

    /// <summary>Readable short form, e.g. "sc-alpha-5.0.0 / 13248297".</summary>
    public string Display => string.IsNullOrEmpty(ChangeNum) ? Branch : $"{Branch} / {ChangeNum}";
}

/// <summary>
/// Finds channels without fixed names: every direct sub-folder of the Star Citizen root
/// that contains Bin64\StarCitizen.exe counts as a channel.
/// </summary>
public static class ChannelScanner
{
    public static IReadOnlyList<GameChannel> Scan(string? scRoot)
    {
        if (string.IsNullOrWhiteSpace(scRoot) || !Directory.Exists(scRoot))
            return [];

        var result = new List<GameChannel>();
        IEnumerable<string> dirs;
        try
        {
            dirs = Directory.EnumerateDirectories(scRoot);
        }
        catch (Exception)
        {
            return [];
        }

        foreach (var dir in dirs)
        {
            var exe = Path.Combine(dir, "Bin64", "StarCitizen.exe");
            if (!File.Exists(exe)) continue;
            var info = new FileInfo(exe);
            result.Add(new GameChannel(
                Name: Path.GetFileName(dir),
                Directory: dir,
                ExePath: exe,
                ExeLastWriteUtc: info.LastWriteTimeUtc,
                ExeSize: info.Length,
                Manifest: BuildManifest.TryLoad(dir)));
        }

        // newest exe first – matches the rule "implement against the newest PTU".
        return result.OrderByDescending(c => c.ExeLastWriteUtc).ToList();
    }

    /// <summary>Checks a candidate for the Star Citizen root folder and returns a message.</summary>
    public static (bool Ok, string Message) Validate(string? scRoot)
    {
        if (string.IsNullOrWhiteSpace(scRoot)) return (false, "No path given.");
        if (!Directory.Exists(scRoot)) return (false, "Folder does not exist.");
        var channels = Scan(scRoot);
        if (channels.Count == 0)
            return (false, "No subfolder with Bin64\\StarCitizen.exe found.");
        return (true, $"{channels.Count} channel(s) found: {string.Join(", ", channels.Select(c => c.Name))}");
    }
}
