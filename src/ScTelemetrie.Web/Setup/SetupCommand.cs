using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using ScTelemetrie.Core.Install;
using ScTelemetrie.Core.Update;

namespace ScTelemetrie.Web.Setup;

/// <summary>
/// Decides at start-up how the exe runs (no service, no firewall rule):
///   double click on the setup exe        → install for this user, start in the background, browser on /settings
///   shortcut "Starmetry" (installed)     → starts the app in the background if needed and opens the browser
///   --server                             → the web app itself (no window; this is how the shortcut starts it)
///   --uninstall                          → uninstall (from "Installed apps")
///   --console                            → the web app with a console window (development, troubleshooting)
///   --autostart                          → Run entry at sign-in: launcher, starts --autostart-run without a window
///   --autostart-run                      → like --server, with splash screen; if Starmetry is already running, exit quietly
///   --after-update                       → in addition to --server: restart after an update, waits for the old instance
///   --guard &lt;version&gt; &lt;folder&gt;         → guard after an update (Setup/UpdateGuard.cs)
/// --server/--autostart/--console run only once (SingleInstance, below).
/// On Linux, in Development or with other arguments → normal start.
/// </summary>
public static class SetupCommand
{
    public const string Server = "--server";
    public const string Console = "--console";
    public const string AfterUpdate = "--after-update";

    /// <summary>Exit code if it ran as setup/launcher; null = start the web app.</summary>
    public static int? TryRun(string[] args)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (Has(args, UpdateGuard.Arg)) return UpdateGuard.Run(args);
        if (Has(args, "--uninstall")) return WindowsSetup.Uninstall(args);
        if (Has(args, Autostart.Arg))
        {
            // Run entry → release the console window right away, start the server without a window
            NativeConsole.Hide();
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, Autostart.RunArg)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = AppContext.BaseDirectory,
                });
                return 0;
            }
            catch (Exception)
            {
                return 1;
            }
        }
        if (Has(args, Server) || Has(args, Autostart.RunArg))
        {
            // only once; after an update the new instance waits for the old one
            return SingleInstance.Enter(console: false, autostart: Has(args, Autostart.RunArg), afterUpdate: Has(args, AfterUpdate));
        }
        if (Has(args, Console))
        {
            NativeConsole.Show();
            return SingleInstance.Enter(console: true, autostart: false, afterUpdate: false);
        }
        if (string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase))
            return null;
        if (args.Length > 0) return null;
        return WindowsSetup.Launch();
    }

    /// <summary>true if the app runs from the install folder and looks for its files there.</summary>
    public static bool UsesOwnFolder(string[] args) =>
        Has(args, Server) || Has(args, Console) || Has(args, Autostart.RunArg);

    /// <summary>Arguments without our own switches, for WebApplication.CreateBuilder.</summary>
    public static string[] WebArgs(string[] args) =>
        args.Where(a => !Own.Contains(a)).ToArray();

    private static readonly HashSet<string> Own = new(StringComparer.OrdinalIgnoreCase) { Console, Server, AfterUpdate, Autostart.Arg, Autostart.RunArg };

    internal static bool Has(string[] args, string name) => args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The server app runs only once. Lock = a named mutex in the global namespace
/// (allowed for mutexes without admin rights; the privilege check only applies to file-mapping and symbolic-link objects –
/// learn.microsoft.com "Kernel object namespaces"). In addition /ping on the port: also detects an instance
/// from another folder or an older version without the lock.
/// </summary>
internal static class SingleInstance
{
    private const string MutexName = @"Global\Starmetry-Server";
    private static Mutex? _held; // hold until the process exits

    /// <summary>Exit code if an instance is already running; null = continue starting.</summary>
    public static int? Enter(bool console, bool autostart, bool afterUpdate)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var port = OwnPort();
        var acquired = TryAcquire(afterUpdate ? TimeSpan.FromSeconds(30) : TimeSpan.Zero);
        var other = !acquired;
        if (!other)
        {
            // after an update the old instance holds the port for a moment
            if (afterUpdate) WaitForPortFree(port, TimeSpan.FromSeconds(30));
            other = Answers(port);
            // We hold the lock, but the port answers: usually the old instance shortly after an update
            // (an older version starts the new one without --after-update and exits about 1 s later). Wait briefly.
            for (var i = 0; other && i < 10; i++)
            {
                Thread.Sleep(500);
                other = Answers(port);
            }
        }

        switch (StartDecision.Decide(other, console, autostart))
        {
            case StartAction.Run:
                return null;
            case StartAction.QuietExit:
                return 0;
            case StartAction.ConsoleAlreadyRunning:
                Console.WriteLine($"Starmetry is already running: http://localhost:{port}/");
                return 1;
            default:
                const uint MB_YESNO = 0x4, MB_ICONINFORMATION = 0x40, MB_SETFOREGROUND = 0x10000, IDYES = 6;
                var answer = MessageBox(IntPtr.Zero,
                    $"Starmetry is already running.\n\nOpen it in the browser (http://localhost:{port}/)?",
                    "Starmetry", MB_YESNO | MB_ICONINFORMATION | MB_SETFOREGROUND);
                if (answer == IDYES)
                {
                    try { Process.Start(new ProcessStartInfo($"http://localhost:{port}/") { UseShellExecute = true }); }
                    catch (Exception) { }
                }
                return 1;
        }
    }

    private static bool TryAcquire(TimeSpan wait)
    {
        try
        {
            var m = new Mutex(false, MutexName);
            bool owned;
            try { owned = m.WaitOne(wait); }
            catch (AbandonedMutexException) { owned = true; } // the previous instance crashed
            if (owned) { _held = m; return true; }
            m.Dispose();
            return false;
        }
        catch (Exception)
        {
            return true; // lock not available → only the port check decides
        }
    }

    private static int OwnPort()
    {
        try { return InstallPlan.ReadPort(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "settings.json")), "HttpPort", InstallPlan.DefaultHttpPort); }
        catch (Exception) { return InstallPlan.DefaultHttpPort; }
    }

    private static bool Answers(int port)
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

    private static void WaitForPortFree(int port, TimeSpan max)
    {
        var until = DateTime.UtcNow + max;
        while (DateTime.UtcNow < until)
        {
            try
            {
                var l = new TcpListener(System.Net.IPAddress.Any, port);
                l.Start();
                l.Stop();
                return;
            }
            catch (SocketException) { Thread.Sleep(500); }
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint MessageBox(IntPtr hwnd, string text, string caption, uint type);
}
