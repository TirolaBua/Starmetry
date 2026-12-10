using System.Security.Cryptography;
using System.Text.Json;

namespace ScTelemetrie.Core.Update;

/// <summary>A release from the GitHub API (releases/latest), only what the update needs.</summary>
public sealed record ReleaseInfo(Version Version, string Tag, string Notes, string? SetupUrl, string? SigUrl, string? PageUrl, bool Prerelease, bool Draft)
{
    public const string Repo = "TirolaBua/Starmetry";
    public const string LatestUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";

    /// <summary>Since 0.22 the update is the Inno setup itself (installer\Starmetry.iss).</summary>
    public static string SetupName(Version v) => $"Starmetry-Setup-{Format(v)}.exe";
    public static string SigName(Version v) => SetupName(v) + ".sig";

    /// <summary>true if the release is suitable as an update: final, not a pre-release, setup and signature present.</summary>
    public bool Installable => !Draft && !Prerelease && SetupUrl is not null && SigUrl is not null;

    /// <summary>Reads the answer from /releases/latest; null for unusable JSON or tag.</summary>
    public static ReleaseInfo? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var tag = Str(r, "tag_name");
            if (tag is null || ParseVersion(tag) is not { } v) return null;
            string? setup = null, sig = null;
            if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = Str(a, "name");
                    var url = Str(a, "browser_download_url");
                    if (name is null || url is null) continue;
                    if (name.Equals(SetupName(v), StringComparison.OrdinalIgnoreCase)) setup = url;
                    else if (name.Equals(SigName(v), StringComparison.OrdinalIgnoreCase)) sig = url;
                }
            }
            return new ReleaseInfo(v, tag, Str(r, "body") ?? "", setup, sig, Str(r, "html_url"),
                Bool(r, "prerelease"), Bool(r, "draft"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"v0.19.1" or "0.19.1" → 0.19.1; suffixes like "-beta" → null.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (t.StartsWith('v') || t.StartsWith('V')) t = t[1..];
        if (!Version.TryParse(t, out var v)) return null;
        return Normalize(v);
    }

    /// <summary>Missing parts as 0, so that 0.19 and 0.19.0 are equal.</summary>
    public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    public static string Format(Version v) => Normalize(v).ToString(3);

    public static bool IsNewer(Version candidate, Version running) => Normalize(candidate) > Normalize(running);

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;
}

/// <summary>A setup in the local setup folder (test builds on the gaming PC, unsigned).</summary>
public sealed record LocalSetup(Version Version, string Path, DateTime BuiltUtc)
{
    /// <summary>Written by the setup into the program folder on every install (installer\Starmetry.iss, [INI]).
    /// Its modification time is the install time.</summary>
    public const string InstallStampName = "install.ini";

    /// <summary>Newest Starmetry-Setup-&lt;version&gt;.exe in the folder: highest version, then newest file. null = none.</summary>
    public static LocalSetup? FindNewest(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
        LocalSetup? best = null;
        foreach (var file in Directory.EnumerateFiles(folder, "Starmetry-Setup-*.exe"))
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(file)["Starmetry-Setup-".Length..];
            if (ReleaseInfo.ParseVersion(name) is not { } v) continue;
            var candidate = new LocalSetup(v, file, File.GetLastWriteTimeUtc(file));
            if (best is null || v > best.Version || (v == best.Version && candidate.BuiltUtc > best.BuiltUtc)) best = candidate;
        }
        return best;
    }

    /// <summary>
    /// Offer the local setup? Higher version, or the same version built after the last install
    /// (test builds keep the version number). Without an install time only a higher version counts.
    /// </summary>
    public bool IsNewerThan(Version running, DateTime? installedUtc)
    {
        var mine = ReleaseInfo.Normalize(Version);
        var theirs = ReleaseInfo.Normalize(running);
        if (mine != theirs) return mine > theirs;
        return installedUtc is { } t && BuiltUtc > t;
    }
}

/// <summary>
/// Signature of the update packages – ECDSA P-256 with SHA-256 over the whole file (since 0.22: the setup exe).
/// The .sig file contains the signature (IEEE P1363, 64 bytes) as Base64 text.
/// Only the maintainer has the private key; the public key is built into the exe (<see cref="UpdatePublicKey"/>).
/// </summary>
public static class ReleaseSigning
{
    /// <summary>New key pair as PEM (private PKCS#8, public SubjectPublicKeyInfo).</summary>
    public static (string PrivatePem, string PublicPem) CreateKeyPair()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (ec.ExportPkcs8PrivateKeyPem(), ec.ExportSubjectPublicKeyInfoPem());
    }

    public static string Sign(byte[] data, string privatePem)
    {
        using var ec = ECDsa.Create();
        ec.ImportFromPem(privatePem);
        if (ec.KeySize != 256) throw new ArgumentException("Key is not P-256.");
        return Convert.ToBase64String(ec.SignData(data, HashAlgorithmName.SHA256));
    }

    public static bool Verify(byte[] data, string signatureText, string publicPem)
    {
        byte[] sig;
        try { sig = Convert.FromBase64String(signatureText.Trim()); }
        catch (FormatException) { return false; }
        if (sig.Length != 64) return false;
        using var ec = ECDsa.Create();
        ec.ImportFromPem(publicPem);
        if (ec.KeySize != 256) return false;
        return ec.VerifyData(data, sig, HashAlgorithmName.SHA256);
    }
}

/// <summary>
/// Public key for the update packages (created with `sct keygen`).
/// Only the maintainer has the private key.
/// New key → replace it here; older installations then have to be updated once by hand.
/// </summary>
public static class UpdatePublicKey
{
    public const string Pem = """
-----BEGIN PUBLIC KEY-----
MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEdRERN6Reu4JXnNwk5xcgf5I7siCy
5IM4Fbkpl+rLTKCNKKTYVKgzw7rdfBtu/9OzN/Z2DzlCc58QV5m5n7DMPw==
-----END PUBLIC KEY-----
""";
}

/// <summary>
/// How Starmetry runs a downloaded setup for an update (Inno Setup command line, jrsoftware.org "Setup Command Line Parameters").
/// /SILENT shows only the progress window, no questions – the update is visible on the PC (Alu, 04.12.2026).
/// To make it fully interactive later, change <see cref="Mode"/> to "".
/// </summary>
public static class UpdateInstall
{
    public const string Mode = "/SILENT";

    /// <summary>/SUPPRESSMSGBOXES only works together with /SILENT or /VERYSILENT.</summary>
    public static string Arguments(string logFile) =>
        string.Join(' ', new[]
        {
            Mode,
            Mode.Length > 0 ? "/SUPPRESSMSGBOXES" : "",
            "/NORESTART",
            $"/LOG=\"{logFile}\"",
        }.Where(a => a.Length > 0));
}

/// <summary>What a start of the web app should do if an instance is already running (it runs only once).</summary>
public enum StartAction
{
    /// <summary>No other instance → start.</summary>
    Run,
    /// <summary>Another instance is running → message box "already running".</summary>
    ShowAlreadyRunning,
    /// <summary>Another instance is running, started from the console → text in the console.</summary>
    ConsoleAlreadyRunning,
    /// <summary>Another instance is running, autostart at sign-in → exit quietly.</summary>
    QuietExit,
}

public static class StartDecision
{
    /// <param name="otherRunning">Lock taken, or Starmetry already answers on the port.</param>
    /// <param name="console">Started with --console.</param>
    /// <param name="autostart">Started with --autostart (Run entry).</param>
    public static StartAction Decide(bool otherRunning, bool console, bool autostart) =>
        !otherRunning ? StartAction.Run
        : autostart ? StartAction.QuietExit
        : console ? StartAction.ConsoleAlreadyRunning
        : StartAction.ShowAlreadyRunning;
}
