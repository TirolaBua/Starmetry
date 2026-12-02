using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net;
using QRCoder;
using ScTelemetrie.Core.Security;

namespace ScTelemetrie.Core.Network;

/// <summary>A network adapter, as far as it matters for choosing the LAN address.</summary>
public sealed record AdapterInfo(
    string Name,
    string Description,
    bool IsUp,
    bool IsLoopbackOrTunnel,
    bool HasIpv4Gateway,
    IReadOnlyList<IPAddress> Ipv4);

/// <summary>An address at which tablets should reach the PC.</summary>
public sealed record LanAddress(IPAddress Address, string Adapter);

/// <summary>
/// Picks the LAN addresses for the QR code:
/// adapter up, no loopback/tunnel, with an IPv4 gateway, private address, no virtual adapter.
/// If nothing is left, adapters without a gateway count too.
/// </summary>
public static class LanAddresses
{
    // [guess] Virtual adapters can only be recognised by name/description.
    private static readonly string[] VirtualMarkers =
    [
        "hyper-v", "vethernet", "wsl", "virtualbox", "vmware", "vpn", "tap-", "tap ", "wintun",
        "wireguard", "tailscale", "zerotier", "hamachi", "npcap", "docker", "virtual", "loopback",
    ];

    public static bool LooksVirtual(AdapterInfo a)
    {
        var text = (a.Name + " " + a.Description).ToLowerInvariant();
        return VirtualMarkers.Any(text.Contains);
    }

    public static IReadOnlyList<LanAddress> Select(IEnumerable<AdapterInfo> adapters)
    {
        var usable = adapters.Where(a => a.IsUp && !a.IsLoopbackOrTunnel && !LooksVirtual(a)).ToList();
        var withGateway = Pick(usable.Where(a => a.HasIpv4Gateway));
        return withGateway.Count > 0 ? withGateway : Pick(usable);
    }

    private static List<LanAddress> Pick(IEnumerable<AdapterInfo> adapters)
    {
        var result = new List<LanAddress>();
        foreach (var a in adapters)
        foreach (var ip in a.Ipv4)
        {
            if (ip.AddressFamily != AddressFamily.InterNetwork) continue;
            var b = ip.GetAddressBytes();
            if (b[0] == 169 && b[1] == 254) continue; // APIPA: no DHCP, useless for tablets
            if (IPAddress.IsLoopback(ip) || !NetworkPolicy.IsPrivate(ip)) continue;
            if (result.Any(r => r.Address.Equals(ip))) continue;
            result.Add(new LanAddress(ip, a.Name));
        }
        return result;
    }

    /// <summary>Adapters of this PC.</summary>
    public static IReadOnlyList<AdapterInfo> ReadAdapters()
    {
        var list = new List<AdapterInfo>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                var props = nic.GetIPProperties();
                list.Add(new AdapterInfo(
                    nic.Name,
                    nic.Description,
                    nic.OperationalStatus == OperationalStatus.Up,
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel,
                    props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                                                    && !g.Address.Equals(IPAddress.Any)),
                    props.UnicastAddresses.Select(u => u.Address)
                        .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork).ToList()));
            }
            catch (NetworkInformationException)
            {
                // the adapter is disappearing – skip it
            }
        }
        return list;
    }

    public static IReadOnlyList<LanAddress> Current() => Select(ReadAdapters());
}

/// <summary>
/// QR code as SVG (QRCoder, MIT). The CSS sets the size via the viewBox.
/// As few and as large modules as possible (some tablet cameras struggled) –
/// error correction L instead of M, and a plain address without a token may be encoded in upper case
/// (QR alphanumeric mode, more compact; scheme and IP address are case-insensitive).
/// Upper case only if that really makes the code smaller.
/// </summary>
public static class QrSvg
{
    public static string Render(string text) => Render(Choose(text));

    private static string Render(QRCodeData data)
    {
        using (data)
        {
            var svg = new SvgQRCode(data);
            return svg.GetGraphic(8, "#000000", "#ffffff", drawQuietZones: true,
                sizingMode: SvgQRCode.SizingMode.ViewBoxAttribute);
        }
    }

    /// <summary>What is actually in the code (for tests and display).</summary>
    public static string EncodedText(string text) => Pick(text).Text;

    /// <summary>Modules per side without the quiet zone (version 1 = 21, version 2 = 25 …).</summary>
    public static int ModulesPerSide(string text)
    {
        using var data = Choose(text);
        return data.ModuleMatrix.Count - 8; // QRCoder includes a quiet zone of 4 modules per side
    }

    private static QRCodeData Choose(string text)
    {
        var (chosen, _) = Pick(text);
        using var generator = new QRCodeGenerator();
        return generator.CreateQrCode(chosen, QRCodeGenerator.ECCLevel.L);
    }

    private static (string Text, int Size) Pick(string text)
    {
        using var generator = new QRCodeGenerator();
        int Size(string t)
        {
            using var d = generator.CreateQrCode(t, QRCodeGenerator.ECCLevel.L);
            return d.ModuleMatrix.Count;
        }

        var best = (text, Size(text));
        if (UpperCaseIsSafe(text))
        {
            var upper = text.ToUpperInvariant();
            var s = Size(upper);
            if (s < best.Item2) best = (upper, s);
        }
        return best;
    }

    /// <summary>Only http(s)://&lt;IP or name&gt;:&lt;port&gt;/ without path, query or token.</summary>
    private static bool UpperCaseIsSafe(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme is not ("http" or "https")) return false;
        return uri.AbsolutePath == "/" && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
               && string.IsNullOrEmpty(uri.UserInfo);
    }
}
