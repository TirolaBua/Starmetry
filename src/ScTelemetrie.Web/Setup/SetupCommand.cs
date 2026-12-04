using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using ScTelemetrie.Core.Install;
using ScTelemetrie.Core.Update;

namespace ScTelemetrie.Web.Setup;

/// <summary>
/// Decides at start-up how the exe runs (no service, no firewall rule; Inno Setup installs and updates):
///   shortcut "Starmetry" (no arguments)  → starts the app in the background if needed and opens the browser
///   --installed                          → like the shortcut, browser on /settings (end of the interactive setup)
///   --server                             → the web app itself (no window; this is how the shortcut starts it)
///   --console                            → the web app with a console window (development, troubleshooting)
///   --autostart                          → Run entry at sign-in: launcher, starts --autostart-run without a window
///   --autostart-run                      → like --server, with splash screen; if Starmetry is already running, exit quietly
/// --server/--autostart/--console run only once (SingleInstance, below).
/// On Linux, in Development or with other arguments → normal start.
/// </summary>
public static class SetupCommand
{
    public const string Server = "--server";
    public const string Console = "--console";
    public const string Installed = "--installed";

    /// <summary>Exit code if it ran as launcher; null = start the web app.</summary>
    public static int? TryRun(string[] args)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (Has(args, Autostart.Arg))
        {
            // Run entry → release the console window right away, start the server without a window
            NativeConsole.Hide();
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, Autostart.RunArg)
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
            return SingleInstance.Enter(console: false, autostart: Has(args, Autostart.RunArg));
        if (Has(args, Console))
        {
            NativeConsole.Show();
            return SingleInstance.Enter(console: true, autostart: false);
        }
        if (Has(args, Installed)) return Launcher.Open("/settings");
        if (string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase))
            return null;
        if (args.Length > 0) return null;
        return Launcher.Open("/");
    }

    /// <summary>true if the app runs from the install folder and looks for its files there.</summary>
    public static bool UsesOwnFolder(string[] args) =>
        Has(args, Server) || Has(args, Console) || Has(args, Autostart.RunArg);

    /// <summary>Arguments without our own switches, for WebApplication.CreateBuilder.</summary>
    public static string[] WebArgs(string[] args) =>
        args.Where(a => !Own.Contains(a)).ToArray();

    private static readonly HashSet<string> Own = new(StringComparer.OrdinalIgnoreCase) { Console, Server, Installed, Autostart.Arg, Autostart.RunArg };

    internal static bool Has(string[] args, string name) => args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Data folder of this process (<see cref="AppPaths"/>) and the HTTP port from its settings.json.</summary>
public static class AppData
{
    public static AppPaths Paths { get; } = AppPaths.Resolve(
        AppContext.BaseDirectory,
        OperatingSystem.IsWindows(),
        string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase),
        Environment.GetEnvironmentVariable(AppPaths.DataDirVariable),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>Program folder of 0.21 and older – there the data was next to the exe.</summary>
    public static string LegacyDir =>
        InstallPlan.InstallDirUnder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static int HttpPort()
    {
        try { return InstallPlan.ReadPort(File.ReadAllText(Paths.SettingsFile), "HttpPort", InstallPlan.DefaultHttpPort); }
        catch (Exception) { return InstallPlan.DefaultHttpPort; }
    }

    /// <summary>
    /// Before the first start: copy the data of 0.21 and older from the program folder (once),
    /// otherwise create settings.json with a free port (5090 or the next free one).
    /// </summary>
    public static IReadOnlyList<string> Prepare()
    {
        Directory.CreateDirectory(Paths.DataDir);
        IReadOnlyList<string> copied = [];
        if (OperatingSystem.IsWindows())
        {
            try { copied = LegacyData.CopyIfNeeded(LegacyDir, Paths.DataDir); }
            catch (Exception) { /* then start with new settings */ }
        }
        if (!File.Exists(Paths.SettingsFile))
        {
            var port = InstallPlan.PickPort(InstallPlan.DefaultHttpPort, IsPortFree);
            File.WriteAllText(Paths.SettingsFile, InstallPlan.NewSettings(port));
        }
        return copied;
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            var l = new TcpListener(System.Net.IPAddress.Any, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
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
    public static int? Enter(bool console, bool autostart)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var port = OwnPort();
        // After an update the setup starts the new version while the old one may still be ending:
        // wait up to 30 s for the lock (the setup stops the old instance before it copies the files).
        var acquired = TryAcquire(autostart ? TimeSpan.Zero : TimeSpan.FromSeconds(30));
        var other = !acquired;
        if (!other)
        {
            WaitForPortFree(port, TimeSpan.FromSeconds(10));
            other = Answers(port);
            // We hold the lock, but the port answers: an old instance without the lock (0.18 and older) – wait briefly.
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
        return AppData.HttpPort();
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
