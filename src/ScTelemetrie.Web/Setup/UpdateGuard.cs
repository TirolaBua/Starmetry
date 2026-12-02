using System.Diagnostics;
using System.Text.Json;
using ScTelemetrie.Core.Install;
using ScTelemetrie.Web.Services;

namespace ScTelemetrie.Web.Setup;

/// <summary>
/// Rollback if the new version does not come up.
/// After the swap the SelfUpdater starts a copy of the OLD exe from update-guard\ with
/// <c>--guard &lt;new version&gt; &lt;install folder&gt;</c>. The guard polls /ping for up to 90 s:
///   - the new version answers → update-result.json "healthy", update-pending.json removed, done
///   - otherwise → stop the new instance, move all *.old back, start the old version, update-result.json "rolled-back"
/// The guard has no web server and does not take the "only once" lock.
/// </summary>
public static class UpdateGuard
{
    public const string Arg = "--guard";
    public const string FolderName = "update-guard";
    public const string PendingFileName = "update-pending.json";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static int Run(string[] args)
    {
        var i = Array.FindIndex(args, a => a.Equals(Arg, StringComparison.OrdinalIgnoreCase));
        if (i < 0 || args.Length < i + 3) return 2;
        var version = args[i + 1];
        var installDir = args[i + 2];
        var exe = Path.Combine(installDir, InstallPlan.ExeName);
        var logPath = Path.Combine(installDir, "update-guard.log");
        void Log(string m)
        {
            try { File.AppendAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {m}{Environment.NewLine}"); } catch (Exception) { }
        }

        Log($"guard {SelfUpdater.Version} waits for {version}");
        var port = InstallPlan.DefaultHttpPort;
        try { port = InstallPlan.ReadPort(File.ReadAllText(Path.Combine(installDir, "settings.json")), "HttpPort", port); }
        catch (Exception) { /* Standard */ }

        var until = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < until)
        {
            if (PingVersion(port) == version)
            {
                Log($"{version} answers on port {port} – healthy");
                Result(installDir, new { status = "healthy", version, previousVersion = SelfUpdater.Version, checkedUtc = DateTime.UtcNow });
                TryDelete(Path.Combine(installDir, PendingFileName));
                return 0;
            }
            Thread.Sleep(2000);
        }

        Log($"{version} did not answer within {Timeout.TotalSeconds:0} s – rolling back to {SelfUpdater.Version}");
        try
        {
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(InstallPlan.ExeName)))
            {
                using (p)
                {
                    if (p.Id == Environment.ProcessId) continue;
                    string? path = null;
                    try { path = p.MainModule?.FileName; } catch (Exception) { }
                    if (path is null || !string.Equals(Path.GetFullPath(path), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase)) continue;
                    try { p.Kill(); p.WaitForExit(5000); Log($"killed pid {p.Id}"); } catch (Exception e) { Log($"kill {p.Id}: {e.Message}"); }
                }
            }

            var guardDir = Path.GetFullPath(Path.Combine(installDir, FolderName));
            var restored = 0;
            foreach (var old in Directory.EnumerateFiles(installDir, "*.old", SearchOption.AllDirectories).ToList())
            {
                if (Path.GetFullPath(old).StartsWith(guardDir, StringComparison.OrdinalIgnoreCase)) continue;
                var target = old[..^4];
                for (var attempt = 0; ; attempt++)
                {
                    try { File.Move(old, target, overwrite: true); restored++; break; }
                    catch (Exception e) when (attempt < 10) { Thread.Sleep(500); if (attempt == 9) Log($"restore {target}: {e.Message}"); }
                }
            }
            Log($"restored {restored} file(s)");
            Result(installDir, new { status = "rolled-back", version, restoredVersion = SelfUpdater.Version, rolledBackUtc = DateTime.UtcNow, restoredFiles = restored });
            TryDelete(Path.Combine(installDir, PendingFileName));

            Process.Start(new ProcessStartInfo(exe, $"{SetupCommand.Server} {SetupCommand.AfterUpdate}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = installDir,
            });
            Log("old version started");
            return 1;
        }
        catch (Exception e)
        {
            Log("rollback failed: " + e);
            return 3;
        }
    }

    private static string? PingVersion(int port)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var json = http.GetStringAsync($"http://localhost:{port}/ping").GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void Result(string installDir, object content)
    {
        try { File.WriteAllText(Path.Combine(installDir, "update-result.json"), JsonSerializer.Serialize(content, Json)); }
        catch (Exception) { }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
    }
}
