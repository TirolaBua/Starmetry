using System.Diagnostics;
using System.IO.Compression;
using System.Net.Sockets;
using System.Net;
using System.Runtime.Versioning;
using Microsoft.Win32;
using ScTelemetrie.Core.Install;
using ScTelemetrie.Web.Services;

namespace ScTelemetrie.Web.Setup;

/// <summary>
/// Setup and uninstall on Windows. The exe is its own setup: Starmetry-Setup-&lt;v&gt;.exe is the same
/// single-file exe; it carries the program files (wwwroot …) as the embedded resource "Starmetry.Payload.zip"
/// (scripts/build.sh).
/// No Windows service, no firewall rule, no administrator rights. It installs for the signed-in user
/// to %LOCALAPPDATA%\Programs\Starmetry; the app runs as an invisible background program.
/// The user allows access from the tablet when the Windows firewall asks on the first start.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsSetup
{
    public const string PayloadResource = "Starmetry.Payload.zip";

    public static string InstallDir =>
        InstallPlan.InstallDirUnder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    private static string InstalledExe => Path.Combine(InstallDir, InstallPlan.ExeName);
    internal static string InstalledExePath => InstalledExe;

    // ===================== Doppelklick =====================

    public static int Launch()
    {
        var exe = Environment.ProcessPath!;

        // Shortcut "Starmetry": start the app if it is not running and open the page – without a window
        if (SamePath(exe, InstalledExe))
        {
            NativeConsole.Hide();
            var p = InstalledPort();
            // splash screen so that it is clear that Starmetry is running (also if it was already running)
            var already = Ping(p);
            using var splash = Splash.Show(already ? "Already running – opening the page …" : "Starting …");
            if (!EnsureServer(p))
            {
                splash?.Dispose();
                NativeConsole.Show();
                Console.WriteLine($"Starmetry did not start. Details: {Path.Combine(InstallDir, "install.log")}");
                Pause();
                return 1;
            }
            var v = PingVersion(p) ?? SelfUpdater.Version;
            splash?.SetStatus(already ? $"Version {v} is already running" : $"Version {v} is running", ok: true);
            OpenBrowser($"http://localhost:{p}/");
            Thread.Sleep(TimeSpan.FromSeconds(2));
            return 0;
        }

        // Setup-exe
        NativeConsole.Show();
        TrySetTitle("Starmetry Setup");
        Console.WriteLine($"Starmetry {SelfUpdater.Version}");
        Console.WriteLine();
        Console.WriteLine($"Installing Starmetry for this Windows user to {InstallDir} …");
        var code = Install();
        if (code != 0)
        {
            Console.WriteLine($"Installation failed. Details: {Path.Combine(InstallDir, "install.log")}");
            Pause();
            return code;
        }

        var port = InstalledPort();
        Console.WriteLine("Starting Starmetry …");
        Console.WriteLine("If Windows asks whether Starmetry may use the network: allow it for private networks – otherwise the tablet cannot connect.");
        var up = EnsureServer(port);
        // Settings is the setup page (Star Citizen folder, telemetry, QR code)
        if (up) OpenBrowser($"http://localhost:{port}/settings");
        Console.WriteLine(up
            ? "Done. Your browser shows the next steps. Later, start Starmetry with the icon on your desktop or in the Start menu."
            : $"Starmetry does not answer yet. Details: {Path.Combine(InstallDir, "install.log")}");
        if (up) Thread.Sleep(TimeSpan.FromSeconds(6));
        else Pause();
        return up ? 0 : 1;
    }

    // ===================== Install (without administrator rights) =====================

    private static int Install()
    {
        Directory.CreateDirectory(InstallDir);
        using var log = new SetupLog(Path.Combine(InstallDir, "install.log"));
        try
        {
            log.Info($"Installing Starmetry {SelfUpdater.Version} to {InstallDir}");
            StopRunning(log);

            // --- Programmdateien ---
            CopyProgram(log);

            // --- Settings and port ---
            var settingsPath = Path.Combine(InstallDir, "settings.json");
            if (!File.Exists(settingsPath))
            {
                var port = InstallPlan.PickPort(InstallPlan.DefaultHttpPort, IsPortFree);
                File.WriteAllText(settingsPath, InstallPlan.NewSettings(port));
                log.Info($"New settings, HTTP port {port}.");
            }
            else
            {
                var json = File.ReadAllText(settingsPath);
                var port = InstallPlan.ReadPort(json, "HttpPort", InstallPlan.DefaultHttpPort);
                if (!IsPortFree(port))
                {
                    var free = InstallPlan.PickPort(port + 1, IsPortFree);
                    File.WriteAllText(settingsPath, InstallPlan.WithHttpPort(json, free));
                    log.Info($"Port {port} is in use – using {free}.");
                }
            }

            // --- Installed apps, shortcuts ---
            WriteUninstallKey(log);
            CreateShortcuts(log);

            log.Info("Installed.");
            return 0;
        }
        catch (Exception e)
        {
            log.Error(e);
            return 1;
        }
    }

    // ===================== Deinstallation =====================

    public static int Uninstall(string[] args)
    {
        NativeConsole.Show();
        TrySetTitle("Starmetry – Uninstall");
        Console.WriteLine("Uninstall Starmetry");
        Console.WriteLine();
        // no confirmation – uninstalling removes everything, including settings and recordings

        using var log = new SetupLog(Path.Combine(Path.GetTempPath(), "starmetry-uninstall.log"));
        try
        {
            StopRunning(log);
            foreach (var s in ShortcutPaths()) TryDelete(s, log);
            Registry.CurrentUser.DeleteSubKeyTree(InstallPlan.UninstallKey, throwOnMissingSubKey: false);
            // remove the autostart entry too
            try { Autostart.Disable(); } catch (Exception e) { log.File($"autostart: {e.Message}"); }

            var running = Environment.ProcessPath!;
            var runningInside = IsInside(running, InstallDir);
            if (Directory.Exists(InstallDir))
            {
                foreach (var f in Directory.EnumerateFiles(InstallDir, "*", SearchOption.AllDirectories).ToList())
                {
                    var rel = Path.GetRelativePath(InstallDir, f);
                    if (SamePath(f, running)) continue;
                    TryDelete(f, log);
                }
                DeleteEmptyDirs(InstallDir);
            }

            if (runningInside)
            {
                // the running exe cannot delete itself: cmd does it shortly after it exits
                Process.Start(new ProcessStartInfo("cmd.exe",
                    $"/c timeout /t 3 /nobreak >nul & del /f /q \"{running}\" & rmdir \"{InstallDir}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                });
            }
            else if (Directory.Exists(InstallDir) && !Directory.EnumerateFileSystemEntries(InstallDir).Any())
            {
                Directory.Delete(InstallDir);
            }

            Console.WriteLine();
            Console.WriteLine("Starmetry was removed.");
            Thread.Sleep(TimeSpan.FromSeconds(4));
            return 0;
        }
        catch (Exception e)
        {
            log.Error(e);
            Pause();
            return 1;
        }
    }

    // ===================== Start in the background =====================

    /// <summary>Is Starmetry running on the port? If not, start it invisibly (--server) and wait up to 60 s.</summary>
    private static bool EnsureServer(int port)
    {
        if (Ping(port)) return true;
        try
        {
            Process.Start(new ProcessStartInfo(InstalledExe, SetupCommand.Server)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = InstallDir,
            });
        }
        catch (Exception)
        {
            return false;
        }
        var until = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < until)
        {
            if (Ping(port)) return true;
            Thread.Sleep(1000);
        }
        return false;
    }

    /// <summary>Stops the running instance from the install folder: politely first (/quit), then by force.</summary>
    private static void StopRunning(SetupLog log)
    {
        var port = InstalledPort();
        if (Ping(port))
        {
            log.Info("Stopping the running Starmetry …");
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                http.PostAsync($"http://localhost:{port}/quit", null).GetAwaiter().GetResult();
            }
            catch (Exception) { /* then by force */ }
        }
        var self = Environment.ProcessId;
        var until = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var others = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(InstallPlan.ExeName))
                .Where(p => p.Id != self && PathOf(p) is { } path && SamePath(path, InstalledExe)).ToList();
            if (others.Count == 0) return;
            if (DateTime.UtcNow > until)
            {
                foreach (var p in others)
                {
                    try { p.Kill(); p.WaitForExit(5000); log.Info($"Closed Starmetry (pid {p.Id})."); }
                    catch (Exception) { /* already gone */ }
                }
                return;
            }
            foreach (var p in others) p.Dispose();
            Thread.Sleep(500);
        }
    }

    private static string? PathOf(Process p)
    {
        try { return p.MainModule?.FileName; }
        catch (Exception) { return null; }
    }

    /// <summary>Version of the running instance from /ping, null if it does not answer.</summary>
    private static string? PingVersion(int port)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var json = http.GetStringAsync($"http://localhost:{port}/ping").GetAwaiter().GetResult();
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool Ping(int port)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var r = http.GetAsync($"http://localhost:{port}/ping").GetAwaiter().GetResult();
            return r.IsSuccessStatusCode && r.Content.ReadAsStringAsync().GetAwaiter().GetResult().Contains("starmetry", StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ===================== Building blocks =====================

    private static void CopyProgram(SetupLog log)
    {
        var self = Environment.ProcessPath!;
        if (!SamePath(self, InstalledExe))
        {
            Retry(() => File.Copy(self, InstalledExe, overwrite: true));
            log.Info($"  {InstallPlan.ExeName}");
        }

        using var payload = typeof(WindowsSetup).Assembly.GetManifestResourceStream(PayloadResource);
        if (payload is not null)
        {
            using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
            var root = Path.GetFullPath(InstallDir + Path.DirectorySeparatorChar);
            var n = 0;
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.EndsWith('/') || entry.Name.Length == 0) continue;
                if (InstallPlan.IsData(entry.FullName)) continue;
                var dst = Path.GetFullPath(Path.Combine(InstallDir, entry.FullName));
                if (!dst.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // no path out of the folder
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                Retry(() => entry.ExtractToFile(dst, overwrite: true));
                n++;
            }
            log.Info($"  program files ({n})");
            return;
        }

        // without embedded program files: from the publish folder next to the exe
        var baseDir = AppContext.BaseDirectory;
        if (!Directory.Exists(Path.Combine(baseDir, "wwwroot")))
            throw new InvalidOperationException("This build contains no program files. Use Starmetry-Setup-<version>.exe.");
        if (SamePath(baseDir, InstallDir)) return;
        foreach (var f in Directory.EnumerateFiles(baseDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(baseDir, f);
            if (SkipFromPublishFolder(rel) || SamePath(f, self)) continue;
            var dst = Path.Combine(InstallDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(f, dst, overwrite: true);
        }
        log.Info("  program files (from the folder next to the setup)");
    }

    /// <summary>Do not copy runtime and update leftovers from the publish folder.</summary>
    private static bool SkipFromPublishFolder(string rel)
    {
        var name = Path.GetFileName(rel);
        return InstallPlan.IsData(rel)
               || rel.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
               || rel.StartsWith("update", StringComparison.OrdinalIgnoreCase)
               || name is "status.json" or "update-result.json" or "install.log";
    }

    private static void WriteUninstallKey(SetupLog log)
    {
        long size = 0;
        try { size = Directory.EnumerateFiles(InstallDir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length); }
        catch (Exception) { /* the size is for display only */ }
        using var key = Registry.CurrentUser.CreateSubKey(InstallPlan.UninstallKey, writable: true);
        foreach (var (name, value) in InstallPlan.UninstallValues(SelfUpdater.Version, InstallDir, size))
            key.SetValue(name, value, value is int ? RegistryValueKind.DWord : RegistryValueKind.String);
        log.Info("  entry in Installed apps");
    }

    private static IEnumerable<string> ShortcutPaths() =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Starmetry.lnk"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Starmetry.lnk"),
    ];

    private static void CreateShortcuts(SetupLog log)
    {
        foreach (var path in ShortcutPaths())
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                Shortcut.Create(path, InstalledExe, InstallDir, "Starmetry – Star Citizen telemetry on your tablet", InstalledExe);
                log.Info($"  shortcut {path}");
            }
            catch (Exception e)
            {
                log.Info($"  shortcut {path} failed: {e.Message}");
            }
        }
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            var l = new TcpListener(IPAddress.Any, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static int InstalledPort()
    {
        try { return InstallPlan.ReadPort(File.ReadAllText(Path.Combine(InstallDir, "settings.json")), "HttpPort", InstallPlan.DefaultHttpPort); }
        catch (Exception) { return InstallPlan.DefaultHttpPort; }
    }

    private static void OpenBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception) { /* the user opens the page by hand */ }
    }

    private static void Pause()
    {
        if (Console.IsInputRedirected) return;
        Console.WriteLine("Press Enter to close this window.");
        Console.ReadLine();
    }

    private static void TrySetTitle(string title)
    {
        try { Console.Title = title; } catch (Exception) { /* no console window */ }
    }

    private static void Retry(Action action)
    {
        for (var i = 0; ; i++)
        {
            try { action(); return; }
            catch (IOException) when (i < 20) { Thread.Sleep(500); }
            catch (UnauthorizedAccessException) when (i < 20) { Thread.Sleep(500); }
        }
    }

    private static void TryDelete(string path, SetupLog log)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) { log.File($"could not delete {path}: {e.Message}"); }
    }

    private static void DeleteEmptyDirs(string dir)
    {
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            DeleteEmptyDirs(sub);
            try { if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub); } catch (Exception) { }
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static bool IsInside(string file, string dir) =>
        Path.GetFullPath(file).StartsWith(Path.GetFullPath(dir).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Writes to the console and install.log.</summary>
    private sealed class SetupLog : IDisposable
    {
        private readonly StreamWriter? _file;

        public SetupLog(string path)
        {
            try { _file = new StreamWriter(path, append: true) { AutoFlush = true }; }
            catch (Exception) { _file = null; }
            File($"---- {DateTime.Now:yyyy-MM-dd HH:mm:ss} Starmetry {SelfUpdater.Version}");
        }

        public void Info(string text)
        {
            Console.WriteLine(text);
            File(text);
        }

        public void Error(Exception e)
        {
            Console.WriteLine();
            Console.WriteLine("ERROR: " + e.Message);
            File("ERROR: " + e);
        }

        public void File(string text) => _file?.WriteLine(text);

        public void Dispose() => _file?.Dispose();
    }
}

public enum AutostartState { Off, On, DisabledInTaskManager, NotSupported }

/// <summary>
/// "Start with Windows" via HKCU\…\Run – no admin needed, starts at every sign-in
/// (learn.microsoft.com "Run and RunOnce Registry Keys"). Disabled in Task Manager → Windows writes
/// a value with the same name under …\Explorer\StartupApproved\Run; first byte 0x02/0x06 = on, otherwise off
/// [not documented by Microsoft; from forensics blogs: windowsir.blogspot.com].
/// </summary>
public static class Autostart
{
    /// <summary>In the Run entry. Windows gives the console exe a window for it → this start is only a launcher
    /// (release the window, start <see cref="RunArg"/> without a window, exit) – like the shortcut.</summary>
    public const string Arg = "--autostart";
    /// <summary>The actual server at autostart: splash screen; exits quietly if Starmetry is already running.</summary>
    public const string RunArg = "--autostart-run";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ValueName = "Starmetry";

    public static AutostartState State
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return AutostartState.NotSupported;
            try
            {
                using var run = Registry.CurrentUser.OpenSubKey(RunKey);
                if (run?.GetValue(ValueName) is not string) return AutostartState.Off;
                using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
                if (approved?.GetValue(ValueName) is byte[] { Length: > 0 } b && b[0] is not (0x02 or 0x06))
                    return AutostartState.DisabledInTaskManager;
                return AutostartState.On;
            }
            catch (Exception)
            {
                return AutostartState.Off;
            }
        }
    }

    /// <summary>Points the Run entry to the installed exe (otherwise the running one); lifts a block from Task Manager.</summary>
    [SupportedOSPlatform("windows")]
    public static void Enable()
    {
        var exe = File.Exists(WindowsSetup.InstalledExePath) ? WindowsSetup.InstalledExePath : Environment.ProcessPath!;
        using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
            run.SetValue(ValueName, $"\"{exe}\" {Arg}", RegistryValueKind.String);
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    [SupportedOSPlatform("windows")]
    public static void Disable()
    {
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true))
            run?.DeleteValue(ValueName, throwOnMissingValue: false);
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
