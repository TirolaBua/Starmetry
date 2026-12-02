using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Text;

namespace ScTelemetrie.Core.Channels;

/// <summary>
/// Finds the running StarCitizen.exe and maps it to a channel by its path.
/// On Windows the path is read with QueryFullProcessImageName. The right
/// PROCESS_QUERY_LIMITED_INFORMATION is enough; no memory of the game is read.
/// </summary>
public static class RunningGame
{
    public const string ProcessName = "StarCitizen";

    /// <summary>Paths of all running StarCitizen.exe (usually one). Empty if none is running.</summary>
    public static IReadOnlyList<string> FindExePaths()
    {
        var result = new List<string>();
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(ProcessName);
        }
        catch (Exception)
        {
            return result;
        }

        foreach (var p in processes)
        {
            using (p)
            {
                var path = TryGetPath(p);
                if (!string.IsNullOrEmpty(path)) result.Add(path);
            }
        }
        return result;
    }

    /// <summary>Channel whose Bin64\StarCitizen.exe is running, otherwise null.</summary>
    public static GameChannel? Detect(IReadOnlyList<GameChannel> channels) => Detect(channels, FindExePaths());

    /// <summary>Maps known exe paths to the channels (ignores case and / vs. \).</summary>
    public static GameChannel? Detect(IReadOnlyList<GameChannel> channels, IReadOnlyList<string> running)
    {
        if (running.Count == 0) return null;
        foreach (var exe in running)
        {
            var full = Normalize(exe);
            var match = channels.FirstOrDefault(c => string.Equals(Normalize(c.ExePath), full, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }
        return null;
    }

    /// <summary>true if any StarCitizen.exe is running (also outside the Star Citizen folder).</summary>
    public static bool IsAnyRunning()
    {
        try
        {
            var ps = Process.GetProcessesByName(ProcessName);
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string Normalize(string path)
    {
        try
        {
            return Path.GetFullPath(path).Replace('/', '\\').TrimEnd('\\');
        }
        catch (Exception)
        {
            return path;
        }
    }

    private static string? TryGetPath(Process p)
    {
        if (OperatingSystem.IsWindows())
        {
            const uint processQueryLimitedInformation = 0x1000;
            var handle = OpenProcess(processQueryLimitedInformation, false, (uint)p.Id);
            if (handle == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                var size = (uint)sb.Capacity;
                return QueryFullProcessImageNameW(handle, 0, sb, ref size) ? sb.ToString(0, (int)size) : null;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        try
        {
            return p.MainModule?.FileName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder exeName, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}

/// <summary>
/// Reads from &lt;channel&gt;\Game.log on which endpoint the game offers the telemetry service.
///
/// Verified with PTU 13248297 and LIVE 13220821. Both write at start-up:
///   [Notice] &lt;Service Startup&gt; Services started with: …
///      Endpoint '127.0.0.1:2942' Secured: False
///      Service 'sc.game.telemetry.v1.GameTelemetryService'
/// Fallback: "[sc.game.telemetry.v1.GameTelemetryService]: 127.0.0.1:2942" (LIVE)
///       or "Local services server is running on 127.0.0.1:2942" (PTU).
/// </summary>
public static partial class GameLog
{
    public const string FileName = "Game.log";
    private const string ServiceName = "sc.game.telemetry.v1.GameTelemetryService";

    // the lines are written in the first seconds after start-up; 4 MB is plenty.
    private const int MaxBytes = 4 * 1024 * 1024;

    [GeneratedRegex(@"Endpoint '(?<host>[^':]+):(?<port>\d{1,5})'")]
    private static partial Regex EndpointRegex();

    [GeneratedRegex(@"\[sc\.game\.telemetry\.v1\.GameTelemetryService\]:\s*(?<host>[\d.]+):(?<port>\d{1,5})")]
    private static partial Regex ServiceListRegex();

    [GeneratedRegex(@"Local services server is running on (?<host>[\d.]+):(?<port>\d{1,5})")]
    private static partial Regex LocalServerRegex();

    public sealed record Endpoint(string Host, int Port, DateTime LogWriteUtc);

    /// <summary>Endpoint from the channel's Game.log, or null.</summary>
    public static Endpoint? FindTelemetryEndpoint(string channelDir)
    {
        var path = Path.Combine(channelDir, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            // the game keeps the file open → read with FileShare.ReadWrite
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var len = (int)Math.Min(fs.Length, MaxBytes);
            var buffer = new byte[len];
            fs.ReadExactly(buffer);
            var text = Encoding.UTF8.GetString(buffer);
            var found = Parse(text);
            return found is null ? null : found with { LogWriteUtc = File.GetLastWriteTimeUtc(path) };
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static Endpoint? Parse(string logText)
    {
        string? lastEndpointHost = null;
        int lastEndpointPort = 0;
        Endpoint? fallback = null;

        foreach (var line in logText.Split('\n'))
        {
            var e = EndpointRegex().Match(line);
            if (e.Success)
            {
                lastEndpointHost = e.Groups["host"].Value;
                lastEndpointPort = int.Parse(e.Groups["port"].Value, CultureInfo.InvariantCulture);
                continue;
            }

            if (lastEndpointHost is not null && line.Contains($"Service '{ServiceName}'", StringComparison.Ordinal))
                return new Endpoint(lastEndpointHost, lastEndpointPort, default);

            if (fallback is null)
            {
                var m = ServiceListRegex().Match(line);
                if (!m.Success) m = LocalServerRegex().Match(line);
                if (m.Success)
                    fallback = new Endpoint(m.Groups["host"].Value,
                        int.Parse(m.Groups["port"].Value, CultureInfo.InvariantCulture), default);
            }

            // a new Notice block ends the endpoint list
            if (line.Contains("[Notice]", StringComparison.Ordinal)) lastEndpointHost = null;
        }
        return fallback;
    }
}
