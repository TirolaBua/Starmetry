using System.Net;
using ScTelemetrie.Core.Network;

namespace ScTelemetrie.Tests;

/// <summary>Choice of the LAN addresses and the QR code.</summary>
public class ConnectTests
{
    private static AdapterInfo Nic(string name, string desc, string ip, bool gateway = true, bool up = true, bool loopTunnel = false) =>
        new(name, desc, up, loopTunnel, gateway, [IPAddress.Parse(ip)]);

    [Fact]
    public void PicksRealAdapterWithGateway()
    {
        var list = LanAddresses.Select([
            Nic("Ethernet", "Intel(R) Ethernet Connection I219-LM", "192.168.1.20"),
            Nic("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", "172.25.16.1", gateway: false),
            Nic("VirtualBox Host-Only Network", "VirtualBox Host-Only Ethernet Adapter", "192.168.56.1", gateway: false),
            Nic("Loopback Pseudo-Interface 1", "Software Loopback Interface 1", "127.0.0.1", loopTunnel: true),
        ]);
        var a = Assert.Single(list);
        Assert.Equal("192.168.1.20", a.Address.ToString());
        Assert.Equal("Ethernet", a.Adapter);
    }

    [Fact]
    public void FiltersVirtualEvenWithGateway()
    {
        var list = LanAddresses.Select([
            Nic("Wi-Fi", "Intel(R) Wi-Fi 6E AX211", "10.0.0.5"),
            Nic("Ethernet 3", "VMware Virtual Ethernet Adapter for VMnet8", "192.168.80.1"),
            Nic("NordLynx", "WireGuard Tunnel", "10.5.0.2"),
            Nic("Tailscale", "Tailscale Tunnel", "100.64.1.2"),
        ]);
        Assert.Equal(["10.0.0.5"], list.Select(a => a.Address.ToString()));
    }

    [Fact]
    public void SeveralRealAdaptersGiveSeveralCodes()
    {
        var list = LanAddresses.Select([
            Nic("Ethernet", "Realtek PCIe GbE", "192.168.1.20"),
            Nic("Wi-Fi", "Intel Wi-Fi", "192.168.1.21"),
        ]);
        Assert.Equal(2, list.Count);
    }

    [Fact]
    public void SkipsDownPublicAndApipa()
    {
        var list = LanAddresses.Select([
            Nic("Ethernet", "Realtek", "192.168.1.20", up: false),
            Nic("Ethernet 2", "Intel", "169.254.10.4"),
            Nic("Ethernet 4", "Intel", "85.10.1.2"),
        ]);
        Assert.Empty(list);
    }

    [Fact]
    public void FallsBackToAdaptersWithoutGateway()
    {
        // e.g. a LAN without a router (fixed IP, no gateway set)
        var list = LanAddresses.Select([Nic("Ethernet", "Realtek", "192.168.0.10", gateway: false)]);
        Assert.Equal("192.168.0.10", Assert.Single(list).Address.ToString());
    }

    [Fact]
    public void QrCodeUsesFewerModules()
    {
        // with error correction M and lower case this address needed version 3 (29 modules)
        const string url = "http://192.168.178.139:5090/";
        Assert.True(QrSvg.ModulesPerSide(url) <= 25, $"{QrSvg.ModulesPerSide(url)} Module");
        // the address stays valid whether encoded in upper or lower case
        Assert.Equal(url, QrSvg.EncodedText(url), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void QrCodeKeepsTokenCase()
    {
        // a token is case-sensitive → never upper case
        const string url = "http://192.168.1.20:5090/?token=AbCdEf";
        Assert.Equal(url, QrSvg.EncodedText(url));
    }

    [Fact]
    public void QrCodeIsScalableSvg()
    {
        var svg = QrSvg.Render("http://192.168.1.20:5080/");
        Assert.Contains("<svg", svg);
        Assert.Contains("viewBox", svg);
        Assert.Contains("#000000", svg, StringComparison.OrdinalIgnoreCase);
    }
}
