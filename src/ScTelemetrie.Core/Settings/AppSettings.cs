using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScTelemetrie.Core.Settings;

public sealed class AppSettings
{
    public const string DefaultScRoot = @"C:\Program Files\Roberts Space Industries\StarCitizen";
    public const int DefaultGamePort = 2942;

    /// <summary>Star Citizen install folder (contains LIVE, PTU, HOTFIX …).</summary>
    public string ScRoot { get; set; } = DefaultScRoot;

    /// <summary>Name of the active channel; empty = newest channel found.</summary>
    public string ActiveChannel { get; set; } = "";

    /// <summary>
    /// Switch automatically to the channel whose StarCitizen.exe is running.
    /// If no game is running, the last active channel stays.
    /// </summary>
    public bool AutoChannel { get; set; } = true;

    /// <summary>Host of the game's gRPC server. Runs on the same PC.</summary>
    public string GameHost { get; set; } = "127.0.0.1";

    /// <summary>
    /// Port per channel, if set. Otherwise: USER.cfg (grpc.client.server.port / .address), then 2942.
    /// </summary>
    public Dictionary<string, int> PortOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Port for HTTP (tablets, certificate download). A change takes effect after a restart.</summary>
    public int HttpPort { get; set; } = 5090;

    /// <summary>Port for HTTPS (needed to keep the screen awake). 0 = off. Takes effect after a restart.</summary>
    public int HttpsPort { get; set; } = 0; // new installations start without HTTPS

    /// <summary>UI updates per second (throttling; the stream delivers about 17/s).</summary>
    public int UiUpdatesPerSecond { get; set; } = 8;

    /// <summary>Optional access token for LAN clients. Empty = no token needed.</summary>
    public string AccessToken { get; set; } = "";

    /// <summary>What happens to UI elements the build does not support: per element id.</summary>
    public Dictionary<string, MissingBehavior> ElementBehavior { get; set; } = new(StringComparer.Ordinal);

    public MissingBehavior DefaultMissingBehavior { get; set; } = MissingBehavior.Disable;

    /// <summary>Check GitHub for a new version at start and once an hour.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>
    /// Folder with locally built setups (Starmetry-Setup-&lt;version&gt;.exe), e.g. publish\setup of the source folder.
    /// Empty = off. Only settable on the PC itself; such setups are installed without a signature check.
    /// </summary>
    public string LocalSetupFolder { get; set; } = "";
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MissingBehavior
{
    Disable,
    Hide,
}

/// <summary>settings.json next to the app. Thread-safe reading/writing.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _gate = new();
    private AppSettings _current;

    public string FilePath { get; }
    public event Action<AppSettings>? Changed;

    public SettingsStore(string filePath)
    {
        FilePath = filePath;
        _current = LoadOrDefault(filePath, out var isNew);
        IsFirstStart = isNew;
        if (isNew) Save(_current);
    }

    /// <summary>true if no settings.json existed at start.</summary>
    public bool IsFirstStart { get; }

    public AppSettings Current
    {
        get { lock (_gate) return Clone(_current); }
    }

    public void Update(Action<AppSettings> change)
    {
        AppSettings snapshot;
        lock (_gate)
        {
            var copy = Clone(_current);
            change(copy);
            Save(copy);
            _current = copy;
            snapshot = Clone(copy);
        }
        Changed?.Invoke(snapshot);
    }

    private void Save(AppSettings s)
    {
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }

    private static AppSettings LoadOrDefault(string path, out bool isNew)
    {
        isNew = !File.Exists(path);
        if (isNew) return new AppSettings();
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new AppSettings();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    private static AppSettings Clone(AppSettings s) =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(s, Json), Json)!;
}
