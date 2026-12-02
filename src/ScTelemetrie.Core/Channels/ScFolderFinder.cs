using System.Text.RegularExpressions;

namespace ScTelemetrie.Core.Channels;

/// <summary>A Star Citizen folder that was found (contains the channels LIVE, PTU …) and where it came from.</summary>
public sealed record ScRootCandidate(string Root, string Source, IReadOnlyList<string> Channels);

/// <summary>
/// Looks for the Star Citizen folder, in this order:
/// running StarCitizen.exe → log of the RSI launcher → default path → usual folders on all drives.
/// A folder is valid if <see cref="ChannelScanner"/> finds at least one channel below it.
/// </summary>
public static partial class ScFolderFinder
{
    // [verified: a launcher log] The log has one JSON object per line, backslashes are doubled:
    //   [Launcher::launch] Launching Star Citizen LIVE from (C:\\Program Files\\Roberts Space Industries\\StarCitizen\\LIVE)
    //   [Pipeline] Installing Star Citizen PTU 5.0.0-ptu.13284307 at C:\\Program Files\\Roberts Space Industries\\StarCitizen (type: update, …)
    [GeneratedRegex(@"Launching Star Citizen \S+ from \((?<p>[^)]+)\)")]
    private static partial Regex LaunchLine();

    [GeneratedRegex(@"Installing Star Citizen \S+ \S+ at (?<p>.+?) \(type:")]
    private static partial Regex InstallLine();

    /// <summary>Root folders from launcher log lines, newest first, without duplicates (not yet checked for validity).</summary>
    public static IReadOnlyList<string> RootsFromLauncherLog(IEnumerable<string> lines)
    {
        var found = new List<string>();
        foreach (var line in lines)
        {
            string? root = null;
            var m = LaunchLine().Match(line);
            if (m.Success)
            {
                var channelDir = Unescape(m.Groups["p"].Value);
                root = ParentOf(channelDir);
            }
            else
            {
                m = InstallLine().Match(line);
                if (m.Success) root = Unescape(m.Groups["p"].Value);
            }
            if (string.IsNullOrWhiteSpace(root)) continue;
            root = Trim(root);
            found.RemoveAll(r => Same(r, root));
            found.Add(root);
        }
        found.Reverse(); // later lines = newer
        return found;
    }

    /// <summary>
    /// Takes a folder entered by hand: "Roberts Space Industries", "StarCitizen", a channel folder
    /// or its Bin64. Returns the folder with the channels, or null.
    /// </summary>
    public static string? NormalizeToRoot(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var path = Trim(input.Trim().Trim('"'));
        var tries = new List<string> { path, Path.Combine(path, "StarCitizen") };
        if (ParentOf(path) is { } parent)
        {
            tries.Add(parent);                        // Kanalordner → StarCitizen
            if (ParentOf(parent) is { } grand) tries.Add(grand); // Bin64 → StarCitizen
        }
        return tries.FirstOrDefault(t => ChannelScanner.Scan(t).Count > 0);
    }

    /// <summary>Searches this PC. Order as described above, each folder only once.</summary>
    public static IReadOnlyList<ScRootCandidate> Find()
    {
        var result = new List<ScRootCandidate>();
        void Try(string? root, string source)
        {
            if (string.IsNullOrWhiteSpace(root)) return;
            var r = Trim(root);
            if (result.Any(c => Same(c.Root, r))) return;
            var channels = ChannelScanner.Scan(r);
            if (channels.Count > 0) result.Add(new ScRootCandidate(r, source, channels.Select(c => c.Name).ToList()));
        }

        foreach (var exe in SafeRunningExes())
            Try(RootFromExe(exe), "running game");

        foreach (var log in LauncherLogFiles())
        {
            IEnumerable<string> lines;
            try { lines = ReadShared(log); }
            catch (Exception) { continue; }
            foreach (var r in RootsFromLauncherLog(lines)) Try(r, "RSI Launcher log");
        }

        Try(Settings.AppSettings.DefaultScRoot, "default folder");

        foreach (var r in DriveGuesses()) Try(r, "drive search");
        return result;
    }

    /// <summary>…\StarCitizen\PTU\Bin64\StarCitizen.exe → …\StarCitizen</summary>
    public static string? RootFromExe(string exePath) => ParentOf(ParentOf(ParentOf(exePath) ?? "") ?? "");

    /// <summary>Usual places on every drive.</summary>
    public static IEnumerable<string> DriveGuesses()
    {
        string[] drives;
        try
        {
            drives = DriveInfo.GetDrives()
                .Where(d => d.DriveType is DriveType.Fixed && d.IsReady)
                .Select(d => d.RootDirectory.FullName).ToArray();
        }
        catch (Exception) { yield break; }
        foreach (var d in drives)
        {
            yield return Path.Combine(d, "Program Files", "Roberts Space Industries", "StarCitizen");
            yield return Path.Combine(d, "Roberts Space Industries", "StarCitizen");
            yield return Path.Combine(d, "StarCitizen");
            yield return Path.Combine(d, "Games", "Roberts Space Industries", "StarCitizen");
        }
    }

    /// <summary>
    /// log.log and log.old.log of the own AppData and of all users' profiles.
    /// </summary>
    public static IEnumerable<string> LauncherLogFiles()
    {
        var dirs = new List<string>();
        try
        {
            var own = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrEmpty(own)) dirs.Add(Path.Combine(own, "rsilauncher", "logs"));
        }
        catch (Exception) { /* ignore */ }
        try
        {
            var users = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", "Users");
            if (Directory.Exists(users))
                foreach (var u in Directory.EnumerateDirectories(users))
                    dirs.Add(Path.Combine(u, "AppData", "Roaming", "rsilauncher", "logs"));
        }
        catch (Exception) { /* ignore */ }

        foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        foreach (var name in new[] { "log.log", "log.old.log" })
        {
            var f = Path.Combine(dir, name);
            bool exists;
            try { exists = File.Exists(f); } catch (Exception) { exists = false; }
            if (exists) yield return f;
        }
    }

    private static IReadOnlyList<string> SafeRunningExes()
    {
        try { return RunningGame.FindExePaths(); }
        catch (Exception) { return []; }
    }

    // the launcher may be writing the file – read it with FileShare.ReadWrite only
    private static List<string> ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        var lines = new List<string>();
        while (sr.ReadLine() is { } l) lines.Add(l);
        return lines;
    }

    private static string Unescape(string jsonPath) => jsonPath.Replace(@"\\", @"\");

    private static string Trim(string p) => p.Length > 3 ? p.TrimEnd('\\', '/') : p;

    private static string? ParentOf(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var t = Trim(path);
        var i = t.LastIndexOfAny(['\\', '/']);
        if (i <= 0) return null;
        var parent = t[..i];
        return parent.EndsWith(':') ? parent + "\\" : parent;
    }

    private static bool Same(string a, string b) => string.Equals(Trim(a), Trim(b), StringComparison.OrdinalIgnoreCase);
}
