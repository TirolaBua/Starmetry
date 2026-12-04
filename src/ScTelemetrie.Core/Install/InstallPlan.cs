using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScTelemetrie.Core.Install;

/// <summary>
/// Platform-independent install facts – testable without Windows.
/// Since 0.22 Inno Setup installs Starmetry (installer\Starmetry.iss): per user, without administrator rights,
/// to %LOCALAPPDATA%\Programs\Starmetry; no service, no firewall rule.
/// </summary>
public static class InstallPlan
{
    public const string AppName = "Starmetry";
    public const string ExeName = "Starmetry.exe";
    public const string Publisher = "TirolaBua";
    public const int DefaultHttpPort = 5090;

    /// <summary>Program folder relative to %LOCALAPPDATA% (up to 0.21 also the data folder).</summary>
    public static string InstallDirUnder(string localAppData) => Path.Combine(localAppData, "Programs", AppName);

    /// <summary>User data (copied from the program folder of 0.21 and older, see <see cref="LegacyData"/>).</summary>
    public static readonly IReadOnlyList<string> DataFiles = ["settings.json", "https.pfx", "https-ca.crt"];
    public static readonly IReadOnlyList<string> DataDirs = ["schemas", "changes", "recordings"];

    public static bool IsData(string relativePath)
    {
        var first = relativePath.Replace('\\', '/').Split('/')[0];
        return DataFiles.Contains(first, StringComparer.OrdinalIgnoreCase) || DataDirs.Contains(first, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>settings.json of a new installation: port 5090 (or the next free one), HTTPS off.</summary>
    public static string NewSettings(int httpPort)
    {
        var node = new JsonObject { ["HttpPort"] = httpPort, ["HttpsPort"] = 0 };
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static int ReadPort(string json, string name, int fallback)
    {
        try
        {
            return JsonNode.Parse(json)?[name] is JsonValue v && v.TryGetValue<int>(out var p) ? p : fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }

    /// <summary>First free port from <paramref name="start"/> (at most 50 further), otherwise <paramref name="start"/>.</summary>
    public static int PickPort(int start, Func<int, bool> isFree)
    {
        for (var p = start; p < start + 50; p++)
            if (isFree(p)) return p;
        return start;
    }
}
