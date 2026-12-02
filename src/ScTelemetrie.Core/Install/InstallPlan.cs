using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScTelemetrie.Core.Install;

/// <summary>
/// Platform-independent parts of setup and uninstall – testable without Windows.
/// They are carried out in ScTelemetrie.Web/Setup/WindowsSetup.cs.
/// No service, no firewall rule → per-user install without administrator rights
/// to %LOCALAPPDATA%\Programs\Starmetry; the app runs as a background program of the user.
/// </summary>
public static class InstallPlan
{
    public const string AppName = "Starmetry";
    public const string ExeName = "Starmetry.exe";
    public const string Publisher = "TirolaBua";
    public const int DefaultHttpPort = 5090;

    /// <summary>Under HKCU (this way a per-user install appears under "Installed apps").</summary>
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Starmetry";

    /// <summary>Install folder relative to %LOCALAPPDATA%.</summary>
    public static string InstallDirUnder(string localAppData) => Path.Combine(localAppData, "Programs", AppName);

    /// <summary>Data that survives updates and reinstalls.</summary>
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

    /// <summary>Sets the port in settings.json (e.g. because 5090 is in use).</summary>
    public static string WithHttpPort(string json, int port)
    {
        var node = JsonNode.Parse(json) as JsonObject ?? new JsonObject();
        node["HttpPort"] = port;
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

    /// <summary>Values for "Installed apps" (HKCU).</summary>
    public static IReadOnlyDictionary<string, object> UninstallValues(string version, string installDir, long sizeBytes)
    {
        var exe = Path.Combine(installDir, ExeName);
        return new Dictionary<string, object>
        {
            ["DisplayName"] = AppName,
            ["DisplayVersion"] = version,
            ["Publisher"] = Publisher,
            ["DisplayIcon"] = exe,
            ["InstallLocation"] = installDir,
            ["UninstallString"] = $"\"{exe}\" --uninstall",
            ["URLInfoAbout"] = "https://github.com/TirolaBua/Starmetry",
            ["NoModify"] = 1,
            ["NoRepair"] = 1,
            ["EstimatedSize"] = (int)Math.Clamp(sizeBytes / 1024, 0, int.MaxValue), // KB, DWORD
        };
    }
}
