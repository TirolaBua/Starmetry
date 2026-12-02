using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace ScTelemetrie.Core.Update;

/// <summary>A release from the GitHub API (releases/latest), only what the update needs.</summary>
public sealed record ReleaseInfo(Version Version, string Tag, string Notes, string? ZipUrl, string? SigUrl, string? PageUrl, bool Prerelease, bool Draft)
{
    public const string Repo = "TirolaBua/Starmetry";
    public const string LatestUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";

    public static string ZipName(Version v) => $"Starmetry-{Format(v)}-win-x64.zip";
    public static string SigName(Version v) => ZipName(v) + ".sig";

    /// <summary>true if the release is suitable as an update: final, not a pre-release, ZIP and signature present.</summary>
    public bool Installable => !Draft && !Prerelease && ZipUrl is not null && SigUrl is not null;

    /// <summary>Reads the answer from /releases/latest; null for unusable JSON or tag.</summary>
    public static ReleaseInfo? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var tag = Str(r, "tag_name");
            if (tag is null || ParseVersion(tag) is not { } v) return null;
            string? zip = null, sig = null;
            if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = Str(a, "name");
                    var url = Str(a, "browser_download_url");
                    if (name is null || url is null) continue;
                    if (name.Equals(ZipName(v), StringComparison.OrdinalIgnoreCase)) zip = url;
                    else if (name.Equals(SigName(v), StringComparison.OrdinalIgnoreCase)) sig = url;
                }
            }
            return new ReleaseInfo(v, tag, Str(r, "body") ?? "", zip, sig, Str(r, "html_url"),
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

/// <summary>
/// Signature of the update packages – ECDSA P-256 with SHA-256 over the whole ZIP.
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

/// <summary>Unpacks an update ZIP only inside the target folder (no "..", no absolute paths).</summary>
public static class SafeZip
{
    public static int ExtractTo(Stream zip, string targetDir)
    {
        var root = Path.GetFullPath(targetDir);
        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        // check everything first, then write – one bad entry aborts everything
        var entries = new List<(ZipArchiveEntry Entry, string Target)>();
        foreach (var e in archive.Entries)
        {
            if (string.IsNullOrEmpty(e.Name)) continue; // folder
            var rel = e.FullName.Replace('\\', '/');
            if (rel.StartsWith('/') || rel.Contains(':') || rel.Split('/').Any(p => p == ".."))
                throw new InvalidDataException($"Unsafe path in update package: {e.FullName}");
            var target = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unsafe path in update package: {e.FullName}");
            entries.Add((e, target));
        }
        if (entries.Count == 0) throw new InvalidDataException("Update package is empty.");
        foreach (var (e, target) in entries)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            e.ExtractToFile(target, overwrite: true);
        }
        return entries.Count;
    }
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
