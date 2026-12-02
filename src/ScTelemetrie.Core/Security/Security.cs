using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography;

namespace ScTelemetrie.Core.Security;

/// <summary>Access rules: private networks only; settings only from the PC itself.</summary>
public static class NetworkPolicy
{
    public static bool IsLoopback(IPAddress? ip)
    {
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return IPAddress.IsLoopback(ip);
    }

    /// <summary>Loopback, RFC 1918, Link-Local, IPv6 ULA (fc00::/7) and link-local (fe80::/10).</summary>
    public static bool IsPrivate(IPAddress? ip)
    {
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10
                   || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                   || (b[0] == 192 && b[1] == 168)
                   || (b[0] == 169 && b[1] == 254);
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            return (b[0] & 0xFE) == 0xFC || ip.IsIPv6LinkLocal;
        }
        return false;
    }
}

/// <summary>
/// HTTPS for the LAN without a public certificate authority.
///
/// Creates its own root CA and, with it, a server certificate for the IP addresses and the name of the PC.
/// The tablets install the root CA once (certificate.crt). The private key of the CA is
/// discarded right after issuing and never stored: so it cannot issue any further
/// certificate, not even for other web sites. Consequence: a new server certificate
/// always needs a new CA too, and the tablets then have to install it again.
///
/// [verified, Chromium certificate_lifetimes.md] The 398-day limit only applies to publicly
/// trusted CAs, not to locally installed ones. Hence a lifetime of 10 years.
/// </summary>
public sealed class LanCertificate
{
    public const string PfxFileName = "https.pfx";
    public const string CaFileName = "https-ca.crt";
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(3650);

    // The PFX exactly as it was created or read from disk.
    // [verified, Windows event log] On Windows a key loaded with LoadPkcs12 cannot be exported again
    // without the Exportable flag ("Key not valid for use in specified state").
    // So it is never re-exported; this original is always what gets saved.
    private readonly byte[] _pfx;

    private LanCertificate(byte[] pfx, byte[] caDer)
    {
        _pfx = pfx;
        Server = X509CertificateLoader.LoadPkcs12(pfx, null);
        CaDer = caDer;
    }

    /// <summary>Server certificate with private key (for Kestrel).</summary>
    public X509Certificate2 Server { get; }

    /// <summary>Root CA in DER format – this is what gets installed on the tablet.</summary>
    public byte[] CaDer { get; }

    public DateTime NotAfterUtc => Server.NotAfter.ToUniversalTime();

    /// <summary>Fingerprint of the CA (SHA-256), for comparing on the tablet.</summary>
    public string CaFingerprint => Convert.ToHexString(SHA256.HashData(CaDer));

    public IReadOnlyList<IPAddress> CoveredAddresses => San()?.EnumerateIPAddresses().ToList() ?? [];
    public IReadOnlyList<string> CoveredNames => San()?.EnumerateDnsNames().ToList() ?? [];

    private X509SubjectAlternativeNameExtension? San() =>
        Server.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();

    /// <summary>New CA + server certificate. The CA key never leaves this method.</summary>
    public static LanCertificate Create(string hostName, IEnumerable<IPAddress> addresses, DateTimeOffset nowUtc)
    {
        var notBefore = nowUtc.AddDays(-1);
        var notAfter = nowUtc.Add(Lifetime);

        using var caKey = RSA.Create(2048);
        var caReq = new CertificateRequest(
            $"CN=Starmetry local CA ({hostName}) {nowUtc:yyyy-MM-dd HH:mm}, O=Starmetry",
            caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        caReq.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        caReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caReq.PublicKey, false));
        using var ca = caReq.CreateSelfSigned(notBefore, notAfter.AddDays(1));

        var serverKey = RSA.Create(2048);
        var req = new CertificateRequest($"CN={hostName}, O=Starmetry", serverKey,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        foreach (var name in DnsNames(hostName)) san.AddDnsName(name);
        foreach (var ip in addresses.Append(IPAddress.Loopback).Distinct()) san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build(critical: false));
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1", "Server Authentication")], false));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, true, false));

        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F; // positive
        using var serverNoKey = req.Create(ca, notBefore, notAfter, serial);
        using var serverWithKey = serverNoKey.CopyWithPrivateKey(serverKey);

        // reload via PFX: Windows (SChannel) cannot work with "ephemeral" keys from CopyWithPrivateKey
        var pfx = serverWithKey.Export(X509ContentType.Pfx);
        return new LanCertificate(pfx, ca.RawData);
    }

    public void Save(string directory)
    {
        Directory.CreateDirectory(directory);
        WriteAtomic(Path.Combine(directory, PfxFileName), _pfx);
        WriteAtomic(Path.Combine(directory, CaFileName), CaDer);
    }

    public static LanCertificate? TryLoad(string directory)
    {
        var pfx = Path.Combine(directory, PfxFileName);
        var ca = Path.Combine(directory, CaFileName);
        if (!File.Exists(pfx) || !File.Exists(ca)) return null;
        try
        {
            var cert = new LanCertificate(File.ReadAllBytes(pfx), File.ReadAllBytes(ca));
            return cert.Server.HasPrivateKey ? cert : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Valid for at least another 30 days?</summary>
    public bool IsFresh(DateTimeOffset nowUtc) => Server.NotAfter.ToUniversalTime() > nowUtc.UtcDateTime.AddDays(30);

    /// <summary>Private IPv4 addresses of the active network adapters of this PC.</summary>
    public static IReadOnlyList<IPAddress> LocalLanAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && NetworkPolicy.IsPrivate(a) && !IPAddress.IsLoopback(a))
                .Distinct()
                .ToList();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    private static IEnumerable<string> DnsNames(string host)
    {
        yield return "localhost";
        if (string.IsNullOrWhiteSpace(host)) yield break;
        var h = host.ToLowerInvariant();
        yield return h;
        if (!h.Contains('.')) yield return h + ".local";
    }

    private static void WriteAtomic(string path, byte[] data)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, overwrite: true);
    }
}
