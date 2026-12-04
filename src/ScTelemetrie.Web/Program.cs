using ScTelemetrie.Core.Schema;
using ScTelemetrie.Core.Settings;
using ScTelemetrie.Web.Components;
using ScTelemetrie.Web.Services;
using ScTelemetrie.Web.Setup;

// Inno Setup installs Starmetry (installer\Starmetry.iss). The exe without arguments is the launcher
// behind the shortcut, --server is the web app in the background (see Setup/SetupCommand.cs).
if (SetupCommand.TryRun(args) is { } setupExit) return setupExit;
var webArgs = SetupCommand.WebArgs(args);

// splash screen also for the autostart after sign-in
var autostartSplash = OperatingSystem.IsWindows() && args.Any(a => a.Equals(Autostart.RunArg, StringComparison.OrdinalIgnoreCase))
    ? Splash.Show("Starting …") : null;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = webArgs,
    // in the background (--server) the working directory can be anything → use the folder of the exe
    ContentRootPath = SetupCommand.UsesOwnFolder(args) ? AppContext.BaseDirectory : null,
});

// Serve static files (CSS, blazor.web.js) also when running unpublished outside
// "Development" (e.g. dotnet run without a launch profile). After dotnet publish
// the files are in wwwroot and this call changes nothing.
builder.WebHost.UseStaticWebAssets();

// Data in its own folder (%LOCALAPPDATA%\Starmetry, see AppPaths), not next to the exe.
// First start of 0.22: copy the data of 0.21 and older from the program folder.
var paths = AppData.Paths;
var migrated = AppData.Prepare();
builder.Services.AddSingleton(paths);
var settingsStore = new SettingsStore(paths.SettingsFile);
builder.Services.AddSingleton(settingsStore);
builder.Services.AddSingleton(sp => new HttpsCertificateService(paths.CertDir, sp.GetRequiredService<ILogger<HttpsCertificateService>>()));

// HTTP for tablets and the certificate download, HTTPS for features the browser only
// allows in secure contexts (keeping the screen awake). Ports from settings.json.
var startSettings = settingsStore.Current;
builder.WebHost.ConfigureKestrel(o =>
{
    o.ListenAnyIP(startSettings.HttpPort > 0 ? startSettings.HttpPort : ScTelemetrie.Core.Install.InstallPlan.DefaultHttpPort);
    if (startSettings.HttpsPort > 0)
    {
        o.ListenAnyIP(startSettings.HttpsPort, listen => listen.UseHttps(https =>
        {
            var certs = o.ApplicationServices.GetRequiredService<HttpsCertificateService>();
            // null = no certificate: the TLS handshake fails, HTTP keeps working
            https.ServerCertificateSelector = (_, _) => certs.Current?.Server;
        }));
    }
});
var schemaCache = new SchemaCache(paths.SchemasDir);
builder.Services.AddSingleton(schemaCache);
// Changes since the last build (changes\)
builder.Services.AddSingleton(new BuildChangeTracker(paths.ChangesDir, schemaCache, paths.RecordingsDir));
builder.Services.AddSingleton<TelemetryHub>();
// QR code and addresses for the tablet
builder.Services.AddSingleton<ConnectInfo>();
builder.Services.AddScoped<UiMessages>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<TelemetryHub>());
// Auto-update via GitHub Releases (downloads and starts the setup)
builder.Services.AddSingleton<UpdateService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<UpdateService>());

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

if (migrated.Count > 0)
    app.Logger.LogWarning("Copied the data of an older version from {Legacy} to {Data}: {Items}", AppData.LegacyDir, paths.DataDir, string.Join(", ", migrated));
AppStatus.Write(paths, app.Logger);

if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/Error", createScopeForErrors: true);

app.UseMiddleware<AccessMiddleware>();
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();

// Root CA to install on the tablet (the /https page explains the steps)
app.MapGet("/certificate.crt", (HttpsCertificateService certs) =>
    certs.Current is { } c
        ? Results.File(c.CaDer, "application/x-x509-ca-cert", "Starmetry-CA.crt")
        : Results.Problem("No HTTPS certificate: " + certs.Error, statusCode: 503));
// Quit – only from the PC itself (setup before replacing the files, button in Settings)
app.MapPost("/quit", (HttpContext ctx, IHostApplicationLifetime life) =>
{
    if (!ScTelemetrie.Core.Security.NetworkPolicy.IsLoopback(ctx.Connection.RemoteIpAddress)) return Results.StatusCode(403);
    life.StopApplication();
    return Results.Ok();
});

// Sign of life. The tablet uses it to test whether the PC name is reachable
// (other origin → CORS). No token needed (AccessMiddleware); it only reveals name, port and version.
app.MapGet("/ping", (HttpContext ctx, ConnectInfo info) =>
{
    ctx.Response.Headers.AccessControlAllowOrigin = "*";
    ctx.Response.Headers.CacheControl = "no-store";
    return Results.Json(new { app = "starmetry", version = info.Version, name = info.HostName, port = info.HttpPort, instance = info.Instance });
});
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

if (autostartSplash is not null && OperatingSystem.IsWindows())
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        if (!OperatingSystem.IsWindows()) return;
        autostartSplash.SetStatus($"Version {AppInfo.Version} is running", ok: true);
        _ = Task.Delay(TimeSpan.FromSeconds(2.5)).ContinueWith(_ =>
        {
            if (OperatingSystem.IsWindows()) autostartSplash.Dispose();
        });
    });
}

app.Run();
return 0;
