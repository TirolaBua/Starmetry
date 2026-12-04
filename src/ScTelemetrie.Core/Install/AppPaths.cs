namespace ScTelemetrie.Core.Install;

/// <summary>
/// Where Starmetry keeps its data. Since 0.22 the program (installed by Inno Setup to
/// %LOCALAPPDATA%\Programs\Starmetry) and the data (%LOCALAPPDATA%\Starmetry) live in separate folders,
/// so that a setup can replace the program folder and the data stays (Known Folders: programs vs. app data).
/// Nothing is written next to the exe any more.
/// </summary>
public sealed class AppPaths(string dataDir)
{
    /// <summary>Overrides the data folder (tests, smoke tests).</summary>
    public const string DataDirVariable = "STARMETRY_DATA_DIR";

    public string DataDir { get; } = dataDir;
    public string SettingsFile => Path.Combine(DataDir, "settings.json");
    public string SchemasDir => Path.Combine(DataDir, "schemas");
    public string ChangesDir => Path.Combine(DataDir, "changes");
    public string RecordingsDir => Path.Combine(DataDir, "recordings");
    /// <summary>HTTPS certificate (https.pfx, https-ca.crt) – directly in the data folder.</summary>
    public string CertDir => DataDir;
    public string StatusFile => Path.Combine(DataDir, "status.json");
    public string LogsDir => Path.Combine(DataDir, "logs");
    public string DownloadDir => Path.Combine(DataDir, "download");

    /// <summary>%LOCALAPPDATA%\Starmetry</summary>
    public static string DataDirUnder(string localAppData) => Path.Combine(localAppData, InstallPlan.AppName);

    /// <summary>
    /// Data folder for this start: <see cref="DataDirVariable"/> if set; on Windows %LOCALAPPDATA%\Starmetry;
    /// otherwise (Linux smoke tests) and in Development the folder of the exe, as before.
    /// </summary>
    public static AppPaths Resolve(string exeDir, bool isWindows, bool development, string? overrideDir, string localAppData)
    {
        if (!string.IsNullOrWhiteSpace(overrideDir)) return new AppPaths(overrideDir);
        if (!isWindows || development) return new AppPaths(exeDir);
        return new AppPaths(DataDirUnder(localAppData));
    }
}

/// <summary>
/// First start of 0.22 after an older version: up to 0.21 the data was next to the exe
/// (%LOCALAPPDATA%\Programs\Starmetry). It is copied (not moved) to the new data folder once –
/// only if the new folder has no settings.json yet.
/// </summary>
public static class LegacyData
{
    /// <summary>Copies settings, certificate, schemas, changes and recordings. Returns the copied entries (relative), empty = nothing to do.</summary>
    public static IReadOnlyList<string> CopyIfNeeded(string legacyDir, string dataDir)
    {
        var copied = new List<string>();
        if (SamePath(legacyDir, dataDir)) return copied;
        if (File.Exists(Path.Combine(dataDir, "settings.json"))) return copied;
        if (!File.Exists(Path.Combine(legacyDir, "settings.json"))) return copied;

        Directory.CreateDirectory(dataDir);
        foreach (var name in InstallPlan.DataFiles)
        {
            var src = Path.Combine(legacyDir, name);
            if (!File.Exists(src)) continue;
            File.Copy(src, Path.Combine(dataDir, name), overwrite: false);
            copied.Add(name);
        }
        foreach (var name in InstallPlan.DataDirs)
        {
            var src = Path.Combine(legacyDir, name);
            if (!Directory.Exists(src)) continue;
            foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(legacyDir, f);
                var dst = Path.Combine(dataDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                if (!File.Exists(dst)) File.Copy(f, dst);
            }
            copied.Add(name + Path.DirectorySeparatorChar);
        }
        return copied;
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
