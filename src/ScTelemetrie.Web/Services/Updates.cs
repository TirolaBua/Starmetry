using System.Net.Http.Headers;
using System.Net;
using System.Text.Json;
using ScTelemetrie.Core.Settings;
using ScTelemetrie.Core.Update;

namespace ScTelemetrie.Web.Services;

public enum UpdateStage { Idle, Checking, Downloading, Verifying, Installing, Restarting, Failed }

/// <summary>
/// Auto-update via GitHub Releases.
///   - query releases/latest at start (after 30 s) and once an hour (unauthenticated: 60/h per public IP)
///   - newer version → <see cref="Available"/> → badge in the header
///   - <see cref="InstallAsync"/>: download ZIP + .sig, verify the signature, unpack to update\, write ready.json →
///     <see cref="SelfUpdater"/> does the rest (swap, restart, guard).
/// </summary>
public sealed class UpdateService(SettingsStore store, ILogger<UpdateService> log) : BackgroundService
{
    private static readonly TimeSpan FirstCheck =
        Environment.GetEnvironmentVariable("STARMETRY_UPDATE_URL") is { Length: > 0 } ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private const long MaxPackageBytes = 300L * 1024 * 1024;

    private static readonly HttpClient Http = CreateClient();
    private readonly string _installDir = AppContext.BaseDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private string? _etag;
    private ReleaseInfo? _latest;

    public static Version Running => ReleaseInfo.ParseVersion(SelfUpdater.Version) ?? new Version(0, 0, 0);

    /// <summary>Newer installable version – otherwise null.</summary>
    public ReleaseInfo? Available { get; private set; }
    public UpdateStage Stage { get; private set; }
    public string? StatusText { get; private set; }
    public DateTime? LastCheckUtc { get; private set; }
    /// <summary>Version that was rolled back by the guard during the last update – no longer offered.</summary>
    public string? RolledBackVersion { get; private set; }

    public bool Busy => Stage is UpdateStage.Checking or UpdateStage.Downloading or UpdateStage.Verifying
        or UpdateStage.Installing or UpdateStage.Restarting;

    public event Action? Changed;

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
        ReadLastResult();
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

            Available = _latest is { Installable: true } r
                        && ReleaseInfo.IsNewer(r.Version, Running)
                        && !string.Equals(ReleaseInfo.Format(r.Version), RolledBackVersion, StringComparison.Ordinal)
                ? r : null;
            if (Available is not null)
                log.LogInformation("Update available: {Version}", ReleaseInfo.Format(Available.Version));
            Set(UpdateStage.Idle, Available is not null ? null
                : _latest is null ? "No release published yet."
                : RolledBackVersion is not null && _latest.Version.ToString(3) == RolledBackVersion
                    ? $"Version {RolledBackVersion} failed to start and was rolled back."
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

    /// <summary>Downloads and verifies the offered version and hands it to the SelfUpdater. Error → <see cref="UpdateStage.Failed"/>.</summary>
    public async Task InstallAsync()
    {
        var r = Available;
        if (r is null || !await _gate.WaitAsync(0)) return;
        try
        {
            var v = ReleaseInfo.Format(r.Version);
            log.LogWarning("Installing update {Version}", v);
            Set(UpdateStage.Downloading, null);
            var zip = await DownloadAsync(r.ZipUrl!);
            var sig = await Http.GetStringAsync(r.SigUrl!);

            Set(UpdateStage.Verifying, null);
            if (!ReleaseSigning.Verify(zip, sig, UpdatePublicKey.Pem))
                throw new InvalidOperationException("Signature check failed – the update was not installed.");

            Set(UpdateStage.Installing, null);
            var updateDir = Path.Combine(_installDir, "update");
            if (Directory.Exists(updateDir)) Directory.Delete(updateDir, recursive: true);
            using (var ms = new MemoryStream(zip)) SafeZip.ExtractTo(ms, updateDir);
            // last: the signal for the SelfUpdater
            await File.WriteAllTextAsync(Path.Combine(updateDir, "ready.json"),
                JsonSerializer.Serialize(new { version = v, source = "github" }));
            Set(UpdateStage.Restarting, null);
        }
        catch (Exception e)
        {
            log.LogError(e, "Update failed");
            Set(UpdateStage.Failed, "Update failed: " + e.Message);
        }
        finally
        {
            _gate.Release();
        }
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

    /// <summary>update-result.json from the last update: remember a rolled-back version.</summary>
    private void ReadLastResult()
    {
        try
        {
            var path = Path.Combine(_installDir, "update-result.json");
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.TryGetProperty("status", out var st) && st.GetString() == "rolled-back"
                && root.TryGetProperty("version", out var v))
            {
                RolledBackVersion = v.GetString();
                StatusText = $"Version {RolledBackVersion} failed to start and was rolled back.";
            }
        }
        catch (Exception e)
        {
            log.LogDebug(e, "update-result.json");
        }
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
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Starmetry", SelfUpdater.Version));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }
}

/// <summary>
/// Applies an update that is waiting in the install folder.
///
/// Steps:
///   1. New files arrive in &lt;install folder&gt;\update\ (same sub-folder structure; UpdateService puts them there).
///   2. update\ready.json is written last, as the "done" signal.
///   3. This service notices it, stops a running recording and swaps the files:
///      every replaced file is renamed to *.old (a running exe can be renamed on Windows,
///      but not overwritten), then the new file is moved into its place.
///   4. The result goes to update-result.json. The update guard (a copy of the old exe) is started,
///      then the new version, and this process exits.
///   5. On the next start without a running guard: *.old becomes *.bak (one version to fall back to),
///      status.json shows the running version.
/// </summary>
public sealed class SelfUpdater(TelemetryHub hub, ILogger<SelfUpdater> log) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _installDir = AppContext.BaseDirectory;
    private string UpdateDir => Path.Combine(_installDir, "update");
    private string ReadyFile => Path.Combine(UpdateDir, "ready.json");

    public static string Version =>
        typeof(SelfUpdater).Assembly.GetName().Version?.ToString(3) ?? "?";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // while the guard checks the new version, the *.old files stay for a rollback
        if (!UpdateGuardPending()) RotateOldFiles();
        WriteJson("status.json", new
        {
            version = Version,
            startedUtc = DateTime.UtcNow,
            pid = Environment.ProcessId,
            exe = Environment.ProcessPath,
        });

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (!File.Exists(ReadyFile)) continue;
                // wait a moment in case files are still being written
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                if (ApplyUpdate())
                {
                    await Task.Delay(500, CancellationToken.None);
                    // The app restarts itself; the new instance waits until the port is free.
                    // Before that, start the guard (a copy of the old exe) – if the new version does not start,
                    // it moves the *.old files back.
                    StartGuard(_appliedVersion);
                    log.LogWarning("Update applied – starting the new version.");
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(InstalledExe,
                        $"{Setup.SetupCommand.Server} {Setup.SetupCommand.AfterUpdate}")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WorkingDirectory = _installDir,
                    });
                    Environment.Exit(0);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private bool ApplyUpdate()
    {
        string newVersion = "?";
        var applied = new List<string>();
        try
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(ReadyFile));
                if (doc.RootElement.TryGetProperty("version", out var v)) newVersion = v.GetString() ?? "?";
            }
            catch (JsonException) { }

            log.LogWarning("Found update to version {Version}", newVersion);
            hub.StopRecording();

            var running = Environment.ProcessPath is { } p ? Path.GetFullPath(p) : null;
            var files = Directory.EnumerateFiles(UpdateDir, "*", SearchOption.AllDirectories)
                .Where(f => !string.Equals(Path.GetFullPath(f), Path.GetFullPath(ReadyFile), StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (files.Count == 0) throw new InvalidOperationException("update\\ contains no files.");

            foreach (var src in files)
            {
                var rel = Path.GetRelativePath(UpdateDir, src);
                var target = Path.Combine(_installDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                // Every replaced file stays as *.old (for a rollback), not only the running exe.
                // A running exe can be renamed, but not overwritten.
                if (File.Exists(target))
                {
                    var old = target + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    try
                    {
                        File.Move(target, old);
                    }
                    catch (IOException)
                    {
                        // renaming blocked (file open) → copy and overwrite
                        File.Copy(target, old, overwrite: true);
                    }
                }
                File.Copy(src, target, overwrite: true);
                File.Delete(src);
                applied.Add(rel);
            }

            File.Delete(ReadyFile);
            CleanEmptyDirs(UpdateDir);
            _appliedVersion = newVersion;
            WriteJson("update-result.json", new
            {
                status = "ok",
                version = newVersion,
                previousVersion = Version,
                appliedUtc = DateTime.UtcNow,
                files = applied,
            });
            return true;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Update failed");
            // move the update folder aside so it is not retried in a loop
            try
            {
                Directory.Move(UpdateDir, Path.Combine(_installDir, $"update-failed-{DateTime.Now:yyyyMMdd-HHmmss}"));
            }
            catch (Exception) { }
            WriteJson("update-result.json", new
            {
                status = "error",
                version = newVersion,
                runningVersion = Version,
                failedUtc = DateTime.UtcNow,
                error = ex.Message,
                appliedBeforeError = applied,
            });
            return false;
        }
    }

    private string _appliedVersion = "?";

    private string InstalledExe => Path.Combine(_installDir, Path.GetFileName(Environment.ProcessPath ?? "Starmetry.exe"));
    private string PendingFile => Path.Combine(_installDir, Setup.UpdateGuard.PendingFileName);

    /// <summary>The guard is still running (update-pending.json, younger than 10 min).</summary>
    private bool UpdateGuardPending()
    {
        try
        {
            if (!File.Exists(PendingFile)) return false;
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(PendingFile) < TimeSpan.FromMinutes(10)) return true;
            File.Delete(PendingFile); // the guard never finished – clean up
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "update-pending.json");
        }
        return false;
    }

    /// <summary>Copies the old exe (*.old) to update-guard\ and starts it there as the guard.</summary>
    private void StartGuard(string newVersion)
    {
        try
        {
            var oldExe = InstalledExe + ".old";
            if (!OperatingSystem.IsWindows() || !File.Exists(oldExe)) return;
            var guardDir = Path.Combine(_installDir, Setup.UpdateGuard.FolderName);
            Directory.CreateDirectory(guardDir);
            var guardExe = Path.Combine(guardDir, Path.GetFileName(InstalledExe));
            File.Copy(oldExe, guardExe, overwrite: true);
            File.WriteAllText(PendingFile, JsonSerializer.Serialize(new { version = newVersion, previousVersion = Version, startedUtc = DateTime.UtcNow }, Json));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(guardExe,
                $"{Setup.UpdateGuard.Arg} {newVersion} \"{_installDir.TrimEnd('\\')}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = guardDir,
            });
            log.LogWarning("Started the guard for version {Version}.", newVersion);
        }
        catch (Exception ex)
        {
            // without a guard the update still goes ahead
            log.LogError(ex, "Could not start the guard");
        }
    }

    /// <summary>*.old from the last update → *.bak (fallback version); older *.bak files are replaced.</summary>
    private void RotateOldFiles()
    {
        try
        {
            foreach (var old in Directory.EnumerateFiles(_installDir, "*.old", SearchOption.AllDirectories))
            {
                var bak = old[..^4] + ".bak";
                try
                {
                    if (File.Exists(bak)) File.Delete(bak);
                    File.Move(old, bak);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Cleaning up after the update");
        }
    }

    private static void CleanEmptyDirs(string dir)
    {
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            CleanEmptyDirs(sub);
            if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub);
        }
    }

    private void WriteJson(string fileName, object content)
    {
        try
        {
            File.WriteAllText(Path.Combine(_installDir, fileName), JsonSerializer.Serialize(content, Json));
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Could not write {File}", fileName);
        }
    }
}
