using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using ScTelemetrie.Core.Install;
using ScTelemetrie.Web.Services;

namespace ScTelemetrie.Web.Setup;

/// <summary>
/// Launcher behind the shortcut "Starmetry" and after the setup. Installing, updating and uninstalling
/// is done by Inno Setup since 0.22 (installer\Starmetry.iss) – no service, no firewall rule, no administrator rights.
/// The app itself runs as an invisible background program (--server).
/// </summary>
[SupportedOSPlatform("windows")]
public static class Launcher
{
    private static string Exe => Environment.ProcessPath!;
    private static string ExeDir => AppContext.BaseDirectory;

    /// <summary>
    /// Starts the app in the background if it is not running and opens the page – without a window, with a short splash screen.
    /// If it is already running: only open the browser (Alu, 04.12.2026).
    /// </summary>
    /// <param name="path">"/" for the shortcut, "/settings" after the first installation (Star Citizen folder, QR code).</param>
    public static int Open(string path)
    {
        NativeConsole.Hide();
        var p = AppData.HttpPort();
        var already = Ping(p);
        using var splash = Splash.Show(already ? "Already running – opening the page …" : "Starting …");
        if (!EnsureServer(p))
        {
            splash?.Dispose();
            NativeConsole.Show();
            Console.WriteLine($"Starmetry did not start. Details: {AppData.Paths.LogsDir}");
            Pause();
            return 1;
        }
        var v = PingVersion(p) ?? AppInfo.Version;
        splash?.SetStatus(already ? $"Version {v} is already running" : $"Version {v} is running", ok: true);
        OpenBrowser($"http://localhost:{p}{path}");
        Thread.Sleep(TimeSpan.FromSeconds(2));
        return 0;
    }

    /// <summary>Is Starmetry running on the port? If not, start it invisibly (--server) and wait up to 60 s.</summary>
    private static bool EnsureServer(int port)
    {
        if (Ping(port)) return true;
        try
        {
            Process.Start(new ProcessStartInfo(Exe, SetupCommand.Server)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = ExeDir,
            });
        }
        catch (Exception)
        {
            return false;
        }
        var until = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < until)
        {
            // the first start after a fresh install takes longer (certificate, settings.json)
            if (Ping(port = AppData.HttpPort())) return true;
            Thread.Sleep(1000);
        }
        return false;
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

    internal static bool Ping(int port)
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
}

/// <summary>
/// Store-ready: true if Starmetry runs as an MSIX package (Microsoft Store). Then there is no own update,
/// no setup and autostart would go through a StartupTask – prepared only, there is no package yet.
/// GetCurrentPackageFullName returns APPMODEL_ERROR_NO_PACKAGE (15700) for a normal process
/// (learn.microsoft.com "GetCurrentPackageFullName function").
/// </summary>
public static class Packaging
{
    private const int AppModelErrorNoPackage = 15700;
    private const int ErrorInsufficientBuffer = 122;

    public static bool IsPackaged { get; } = Detect();

    private static bool Detect()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 2)) return false;
        try
        {
            uint length = 0;
            var rc = GetCurrentPackageFullName(ref length, null);
            return rc == ErrorInsufficientBuffer; // there is a package name
        }
        catch (Exception)
        {
            return false; // API missing → not packaged
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, char[]? packageFullName);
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

    /// <summary>Points the Run entry to the running exe (the installed one); lifts a block from Task Manager.</summary>
    [SupportedOSPlatform("windows")]
    public static void Enable()
    {
        var exe = Environment.ProcessPath!;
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
