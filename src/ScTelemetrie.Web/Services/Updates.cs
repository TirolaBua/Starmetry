using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net;
using System.Text.Json;
using ScTelemetrie.Core.Install;
using ScTelemetrie.Core.Settings;
using ScTelemetrie.Core.Update;

namespace ScTelemetrie.Web.Services;

public enum UpdateStage { Idle, Checking, Downloading, Verifying, Installing, Restarting, Failed }

/// <summary>
/// Auto-update via GitHub Releases.
///   - query releases/latest at start (after 30 s) and once an hour (unauthenticated: 60/h per public IP)
///   - newer version → <see cref="Available"/> → badge in the header
///   - <see cref="InstallAsync"/>: download Starmetry-Setup-&lt;v&gt;.exe + .sig to the data folder (download\), verify the signature,
///     start the setup (<see cref="UpdateInstall.Arguments"/>, /SILENT) and exit. The setup replaces the program files
///     and starts the new version; the page reconnects. No automatic rollback (Alu, 04.12.2026).
/// Not in an MSIX package (Store) and not outside Windows.
/// Local test builds: "Check local" looks into <see cref="AppSettings.LocalSetupFolder"/> (set on the PC only)
/// and offers a newer setup from there (<see cref="LocalSetup.IsNewerThan"/>). It is installed without a signature
/// check – whoever can write to that folder on the PC already controls this Windows account.
/// </summary>
public sealed class UpdateService(SettingsStore store, AppPaths paths, TelemetryHub hub, IHostApplicationLifetime life, ILogger<UpdateService> log) : BackgroundService
{
    private static readonly TimeSpan FirstCheck =
        Environment.GetEnvironmentVariable("STARMETRY_UPDATE_URL") is { Length: > 0 } ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private const long MaxPackageBytes = 300L * 1024 * 1024;

    private static readonly HttpClient Http = CreateClient();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private string? _etag;
    private ReleaseInfo? _latest;

    public static Version Running => ReleaseInfo.ParseVersion(AppInfo.Version) ?? new Version(0, 0, 0);

    /// <summary>Own updates only for the installed Windows app (the Store updates packages itself).</summary>
    public static bool Supported => OperatingSystem.IsWindows() && !Setup.Packaging.IsPackaged;

    /// <summary>Newer installable version – otherwise null.</summary>
    public ReleaseInfo? Available { get; private set; }
    public UpdateStage Stage { get; private set; }
    public string? StatusText { get; private set; }
    public DateTime? LastCheckUtc { get; private set; }
    /// <summary>Version before the last update, if this start is the first one after an update (from status.json).</summary>
    public string? UpdatedFrom { get; private set; }

    public bool Busy => Stage is UpdateStage.Checking or UpdateStage.Downloading or UpdateStage.Verifying
        or UpdateStage.Installing or UpdateStage.Restarting;

    public event Action? Changed;

    /// <summary>Newer setup in the local setup folder – otherwise null.</summary>
    public LocalSetup? LocalAvailable { get; private set; }
    /// <summary>Result of the last "Check local".</summary>
    public string? LocalStatusText { get; private set; }

    /// <summary>A local setup folder is set.</summary>
    public bool LocalEnabled => !string.IsNullOrWhiteSpace(store.Current.LocalSetupFolder);

    /// <summary>Install time of this installation (modification time of install.ini); null = unknown.</summary>
    private static DateTime? InstalledUtc
    {
        get
        {
            var stamp = Path.Combine(AppContext.BaseDirectory, LocalSetup.InstallStampName);
            return File.Exists(stamp) ? File.GetLastWriteTimeUtc(stamp) : null;
        }
    }

    /// <summary>Looks into the local setup folder (button "Check local", no limit – it is only a folder).</summary>
    public void CheckLocal()
    {
        var folder = store.Current.LocalSetupFolder;
        LocalAvailable = null;
        try
        {
            if (string.IsNullOrWhiteSpace(folder)) LocalStatusText = "No local setup folder set.";
            else if (!Directory.Exists(folder)) LocalStatusText = "Local setup folder not found.";
            else if (LocalSetup.FindNewest(folder) is not { } s) LocalStatusText = "No local setup found.";
            else if (!s.IsNewerThan(Running, InstalledUtc))
                LocalStatusText = $"No newer local build (newest: {ReleaseInfo.Format(s.Version)}, {s.BuiltUtc.ToLocalTime():dd.MM. HH:mm}).";
            else
            {
                LocalAvailable = s;
                LocalStatusText = null;
            }
        }
        catch (Exception e)
        {
            LocalStatusText = "Local check failed: " + e.Message;
        }
        Changed?.Invoke();
    }

    /// <summary>Copies the offered local setup to download\, starts it and exits. No signature check (see above).</summary>
    public async Task InstallLocalAsync()
    {
        var s = LocalAvailable;
        if (s is null || !await _gate.WaitAsync(0)) return;
        string? setupFile = null;
        try
        {
            if (!Supported) throw new PlatformNotSupportedException("Updates are only available in the installed Windows app.");
            var v = ReleaseInfo.Format(s.Version);
            log.LogWarning("Installing local build {Version} from {Path}", v, s.Path);
            Set(UpdateStage.Installing, null);
            Directory.CreateDirectory(paths.DownloadDir);
            setupFile = Path.Combine(paths.DownloadDir, ReleaseInfo.SetupName(s.Version));
            File.Copy(s.Path, setupFile, overwrite: true);
            StartSetup(setupFile, v);
        }
        catch (Exception e)
        {
            log.LogError(e, "Local update failed");
            if (setupFile is not null) TryDelete(setupFile);
            Set(UpdateStage.Failed, "Update failed: " + e.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    public string StageText => Stage switch
    {
        UpdateStage.Checking => "checking …",
        UpdateStage.Downloading => "downloading …",
        UpdateStage.Verifying => "verifying …",
        UpdateStage.Installing => "installing …",
        UpdateStage.Restarting => "restarting …",
        _ => StatusText ?? "",
    };

    /// <summary>"Check now" at most every 2 minutes – for all devices together
    /// (the GitHub limit counts per public IP).</summary>
    public static readonly TimeSpan ManualCooldown = TimeSpan.FromMinutes(2);
    private DateTime _lastManualUtc = DateTime.MinValue;
    private readonly object _manualGate = new();

    /// <summary>How long "Check now" stays blocked; 0 = available.</summary>
    public TimeSpan ManualCheckWait
    {
        get
        {
            var left = _lastManualUtc + ManualCooldown - DateTime.UtcNow;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    /// <summary>Checks right away (button "Check now"). false = still blocked.</summary>
    public bool CheckNow()
    {
        lock (_manualGate)
        {
            if (ManualCheckWait > TimeSpan.Zero) return false;
            _lastManualUtc = DateTime.UtcNow;
        }
        if (_wake.CurrentCount == 0) _wake.Release();
        Changed?.Invoke();
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        UpdatedFrom = AppStatus.PreviousVersion;
        CleanDownloads();
        if (!Supported && Environment.GetEnvironmentVariable("STARMETRY_UPDATE_URL") is not { Length: > 0 })
        {
            StatusText = Setup.Packaging.IsPackaged ? "Updates come from the Microsoft Store." : "Updates are only available on Windows.";
            return;
        }
        try { await _wake.WaitAsync(FirstCheck, stoppingToken); }
        catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            if (store.Current.CheckForUpdates || _manual) await CheckAsync(stoppingToken);
            _manual = false;
            try
            {
                if (await _wake.WaitAsync(Interval, stoppingToken)) _manual = true;
            }
            catch (OperationCanceledException) { return; }
        }
    }

    private bool _manual;

    /// <summary>Time (PC clock) of the next automatic check, for the error message.</summary>
    private static string NextTry => DateTime.Now.Add(Interval).ToString("HH:mm");

    private async Task CheckAsync(CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct)) return; // an update is running right now
        try
        {
            Set(UpdateStage.Checking, null);
            // STARMETRY_UPDATE_URL: for tests only (local stand-in for the GitHub API)
            var url = Environment.GetEnvironmentVariable("STARMETRY_UPDATE_URL") is { Length: > 0 } u ? u : ReleaseInfo.LatestUrl;
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (_etag is not null) req.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(_etag));
            using var res = await Http.SendAsync(req, ct);
            LastCheckUtc = DateTime.UtcNow;
            if (res.StatusCode == HttpStatusCode.NotModified)
            {
                // unchanged – _latest stays
            }
            else if (res.StatusCode == HttpStatusCode.NotFound)
            {
                _latest = null;
                _etag = null;
            }
            else if (!res.IsSuccessStatusCode)
            {
                // 403/429 = GitHub API limit reached: stay quiet, next attempt in an hour
                log.LogInformation("Update check: HTTP {Status}", (int)res.StatusCode);
                Set(UpdateStage.Idle, $"Update check failed (HTTP {(int)res.StatusCode}), next try at {NextTry}.");
                return;
            }
            else
            {
                _latest = ReleaseInfo.Parse(await res.Content.ReadAsStringAsync(ct));
                _etag = res.Headers.ETag?.Tag;
            }

            Available = _latest is { Installable: true } r && ReleaseInfo.IsNewer(r.Version, Running) ? r : null;
            if (Available is not null)
                log.LogInformation("Update available: {Version}", ReleaseInfo.Format(Available.Version));
            Set(UpdateStage.Idle, Available is not null ? null
                : _latest is null ? "No release published yet."
                : "Starmetry is up to date.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            log.LogInformation("Update check failed: {Error}", e.Message);
            Set(UpdateStage.Idle, $"Update check failed, next try at {NextTry}.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Downloads and verifies the offered setup, starts it and exits. Error → <see cref="UpdateStage.Failed"/>.</summary>
    public async Task InstallAsync()
    {
        var r = Available;
        if (r is null || !await _gate.WaitAsync(0)) return;
        string? setupFile = null;
        try
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Updates are only available on Windows.");
            var v = ReleaseInfo.Format(r.Version);
            log.LogWarning("Installing update {Version}", v);
            Set(UpdateStage.Downloading, null);
            var setup = await DownloadAsync(r.SetupUrl!);
            var sig = await Http.GetStringAsync(r.SigUrl!);

            Set(UpdateStage.Verifying, null);
            if (!ReleaseSigning.Verify(setup, sig, UpdatePublicKey.Pem))
                throw new InvalidOperationException("Signature check failed – the update was not installed.");

            Set(UpdateStage.Installing, null);
            Directory.CreateDirectory(paths.DownloadDir);
            Directory.CreateDirectory(paths.LogsDir);
            setupFile = Path.Combine(paths.DownloadDir, ReleaseInfo.SetupName(r.Version));
            await File.WriteAllBytesAsync(setupFile, setup);
            // check the file on disk once more (it is what gets started)
            if (!ReleaseSigning.Verify(await File.ReadAllBytesAsync(setupFile), sig, UpdatePublicKey.Pem))
                throw new InvalidOperationException("Signature check failed – the update was not installed.");

            StartSetup(setupFile, v);
        }
        catch (Exception e)
        {
            log.LogError(e, "Update failed");
            if (setupFile is not null) TryDelete(setupFile);
            Set(UpdateStage.Failed, "Update failed: " + e.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Starts the setup (/SILENT) and exits so that it can replace the files.</summary>
    private void StartSetup(string setupFile, string v)
    {
        Directory.CreateDirectory(paths.LogsDir);
        hub.StopRecording();
        var logFile = Path.Combine(paths.LogsDir, $"setup-{v}.log");
        Process.Start(new ProcessStartInfo(setupFile, UpdateInstall.Arguments(logFile))
        {
            UseShellExecute = false,
            WorkingDirectory = paths.DownloadDir,
        });
        Set(UpdateStage.Restarting, null);
        log.LogWarning("Started the setup for {Version} – exiting so it can replace the files.", v);
        // exit cleanly; the setup waits for it (installer\Starmetry.iss, PrepareToInstall) and starts the new version
        _ = Task.Delay(TimeSpan.FromSeconds(1)).ContinueWith(_ => life.StopApplication());
    }

    /// <summary>Removes setups of earlier updates from download\.</summary>
    private void CleanDownloads()
    {
        try
        {
            if (!Directory.Exists(paths.DownloadDir)) return;
            foreach (var f in Directory.EnumerateFiles(paths.DownloadDir)) TryDelete(f);
        }
        catch (Exception e)
        {
            log.LogDebug(e, "Cleaning download\\");
        }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (Exception) { /* still in use – next start */ }
    }

    private static async Task<byte[]> DownloadAsync(string url)
    {
        using var res = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        res.EnsureSuccessStatusCode();
        if (res.Content.Headers.ContentLength > MaxPackageBytes) throw new InvalidOperationException("Update package too large.");
        await using var s = await res.Content.ReadAsStreamAsync();
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        int n;
        while ((n = await s.ReadAsync(buf)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length > MaxPackageBytes) throw new InvalidOperationException("Update package too large.");
        }
        return ms.ToArray();
    }

    private void Set(UpdateStage stage, string? text)
    {
        Stage = stage;
        StatusText = text;
        Changed?.Invoke();
    }

    private static HttpClient CreateClient()
    {
        var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Starmetry", AppInfo.Version));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }
}

/// <summary>Version of the running app.</summary>
public static class AppInfo
{
    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "?";
}

/// <summary>
/// status.json in the data folder: running version, start time, exe. If the version written by the previous start
/// differs, this start is the first one after an update ("updated from x to y", shown in Settings).
/// </summary>
public static class AppStatus
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Version before this start if it differs from the running one; otherwise null.</summary>
    public static string? PreviousVersion { get; private set; }

    public static void Write(AppPaths paths, ILogger log)
    {
        try
        {
            if (File.Exists(paths.StatusFile))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(paths.StatusFile));
                if (doc.RootElement.TryGetProperty("version", out var v) && v.GetString() is { } prev && prev != AppInfo.Version)
                {
                    PreviousVersion = prev;
                    log.LogWarning("Updated from {Previous} to {Version}", prev, AppInfo.Version);
                }
            }
        }
        catch (Exception e)
        {
            log.LogDebug(e, "status.json");
        }
        try
        {
            File.WriteAllText(paths.StatusFile, JsonSerializer.Serialize(new
            {
                version = AppInfo.Version,
                previousVersion = PreviousVersion,
                startedUtc = DateTime.UtcNow,
                pid = Environment.ProcessId,
                exe = Environment.ProcessPath,
            }, Json));
        }
        catch (Exception e)
        {
            log.LogDebug(e, "Could not write status.json");
        }
    }
}
