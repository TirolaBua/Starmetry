using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using ScTelemetrie.Core.Network;
using ScTelemetrie.Core.Security;
using ScTelemetrie.Core.Settings;

namespace ScTelemetrie.Web.Services;

/// <summary>
/// Only allows private networks. If a token is set, LAN clients need it
/// (call once with ?token=…, then a cookie). The PC itself needs no token.
/// </summary>
public sealed class AccessMiddleware(RequestDelegate next, SettingsStore settings)
{
    private const string CookieName = "sct_token";

    public async Task InvokeAsync(HttpContext ctx)
    {
        var ip = ctx.Connection.RemoteIpAddress;
        if (!NetworkPolicy.IsPrivate(ip))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsync("Only reachable from the local network.");
            return;
        }

        var token = settings.Current.AccessToken;
        // /ping needs no token: the tablet uses it to check the PC name before it has a cookie there
        if (!string.IsNullOrEmpty(token) && !NetworkPolicy.IsLoopback(ip) && !ctx.Request.Path.Equals("/ping", StringComparison.OrdinalIgnoreCase))
        {
            if (ctx.Request.Query.TryGetValue("token", out var q) && Matches(q.ToString(), token))
            {
                ctx.Response.Cookies.Append(CookieName, q.ToString(), new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Strict,
                    MaxAge = TimeSpan.FromDays(365),
                });
            }
            else if (!(ctx.Request.Cookies.TryGetValue(CookieName, out var c) && Matches(c, token)))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await ctx.Response.WriteAsync("Token missing. Open the page once with ?token=…");
                return;
            }
        }

        await next(ctx);
    }

    private static bool Matches(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}

/// <summary>
/// Addresses and QR codes for connecting a tablet.
/// The QR code contains the LAN IP; the tablet then switches to the PC name by itself (app.js).
/// </summary>
public sealed class ConnectInfo(SettingsStore settings)
{
    private readonly ConcurrentDictionary<string, string> _qr = new();
    private readonly object _gate = new();
    private IReadOnlyList<LanAddress> _addresses = [];
    private DateTime _readAt = DateTime.MinValue;

    /// <summary>Random per process: the tablet uses it to check that the name points to the same PC.</summary>
    public string Instance { get; } = Guid.NewGuid().ToString("N");

    public string Version { get; } =
        typeof(ConnectInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0] ?? "?";

    /// <summary>PC name in lower case (DNS name, not the NetBIOS name cut to 15 characters).</summary>
    public string HostName { get; } = ReadHostName();

    /// <summary>The HTTP port Kestrel listens on (see Program.cs).</summary>
    public int HttpPort => settings.Current.HttpPort > 0 ? settings.Current.HttpPort : ScTelemetrie.Core.Install.InstallPlan.DefaultHttpPort;

    /// <summary>LAN addresses, re-read at most every 10 s.</summary>
    public IReadOnlyList<LanAddress> Addresses
    {
        get
        {
            lock (_gate)
            {
                if (DateTime.UtcNow - _readAt > TimeSpan.FromSeconds(10))
                {
                    try { _addresses = LanAddresses.Current(); }
                    catch { _addresses = []; }
                    _readAt = DateTime.UtcNow;
                }
                return _addresses;
            }
        }
    }

    public string UrlFor(IPAddress ip) => $"http://{ip}:{HttpPort}/" + TokenQuery;

    public string NameUrl => $"http://{HostName}:{HttpPort}/";

    /// <summary>If an access token is set, it goes into the QR code so the tablet gets in without typing.</summary>
    private string TokenQuery =>
        string.IsNullOrEmpty(settings.Current.AccessToken) ? "" : "?token=" + Uri.EscapeDataString(settings.Current.AccessToken);

    public string QrFor(string url) => _qr.GetOrAdd(url, QrSvg.Render);

    private static string ReadHostName()
    {
        try
        {
            var n = Dns.GetHostName();
            if (!string.IsNullOrWhiteSpace(n)) return n.Trim().ToLowerInvariant();
        }
        catch { /* see below */ }
        return Environment.MachineName.ToLowerInvariant();
    }
}

/// <summary>
/// Holds the HTTPS certificate. Kestrel asks for <see cref="Current"/> on every connection,
/// so a newly created certificate takes effect without a restart.
/// </summary>
public sealed class HttpsCertificateService
{
    private readonly string _dir;
    private readonly ILogger<HttpsCertificateService> _log;
    private LanCertificate? _current;

    /// <summary>
    /// Certificate errors must never crash the app – then only HTTP runs.
    /// </summary>
    public HttpsCertificateService(string directory, ILogger<HttpsCertificateService> log)
    {
        _dir = directory;
        _log = log;
        try
        {
            var loaded = LanCertificate.TryLoad(directory);
            _current = loaded is not null && loaded.IsFresh(DateTimeOffset.UtcNow)
                ? loaded
                : CreateAndSave(loaded is null ? "no certificate yet" : "certificate expires soon");
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    /// <summary>null = no certificate, HTTPS does not work (see <see cref="Error"/>).</summary>
    public LanCertificate? Current => _current;

    /// <summary>Last error while loading/creating, otherwise null.</summary>
    public string? Error { get; private set; }

    private void Fail(Exception ex)
    {
        Error = ex.Message;
        _log.LogError(ex, "HTTPS certificate not available – only HTTP is running");
    }

    /// <summary>IP addresses of the PC that the certificate does not cover (e.g. after an IP change).</summary>
    public IReadOnlyList<IPAddress> UncoveredAddresses()
    {
        if (_current is null) return [];
        var covered = _current.CoveredAddresses;
        return LanCertificate.LocalLanAddresses().Where(a => !covered.Contains(a)).ToList();
    }

    /// <summary>New CA + server certificate. The tablets then have to install the new CA.</summary>
    public void Regenerate()
    {
        try
        {
            _current = CreateAndSave("requested");
            Error = null;
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    private LanCertificate CreateAndSave(string reason)
    {
        var addresses = LanCertificate.LocalLanAddresses();
        var cert = LanCertificate.Create(Environment.MachineName, addresses, DateTimeOffset.UtcNow);
        try
        {
            cert.Save(_dir);
        }
        catch (Exception ex)
        {
            // use the certificate anyway; a new one is created on the next start
            _log.LogWarning(ex, "Could not save the HTTPS certificate");
        }
        _log.LogInformation("Created HTTPS certificate ({Reason}) for {Addresses}", reason, string.Join(", ", addresses));
        return cert;
    }
}
