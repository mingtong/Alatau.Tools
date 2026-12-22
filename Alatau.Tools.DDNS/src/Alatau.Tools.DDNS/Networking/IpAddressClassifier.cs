using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Alatau.Tools.DDNS.Networking;

public enum Ipv6AddressScope
{
    GlobalUnicast,
    UniqueLocal,
    LinkLocal,
    Loopback,
    Unspecified,
    Multicast,
    SpecialOrTunnel,
    Other
}

public static class IpAddressClassifier
{
    private static readonly string[] VirtualKeywords =
    [
        "vEthernet",
        "Hyper-V",
        "WSL",
        "Docker",
        "VMware",
        "VirtualBox",
        "Tailscale",
        "ZeroTier",
        "WireGuard",
        "TAP-Windows",
        "Wintun",
        "Npcap",
        "Bluetooth",
        "Radmin",
        "Hamachi",
        "Pseudo",
        "Virtual",
        "VPN"
    ];

    public static Ipv6AddressScope ClassifyIpv6(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.AddressFamily != AddressFamily.InterNetworkV6 || address.IsIPv4MappedToIPv6)
        {
            return Ipv6AddressScope.Other;
        }

        if (address.Equals(IPAddress.IPv6None))
        {
            return Ipv6AddressScope.Unspecified;
        }

        if (IPAddress.IsLoopback(address))
        {
            return Ipv6AddressScope.Loopback;
        }

        if (address.IsIPv6Multicast)
        {
            return Ipv6AddressScope.Multicast;
        }

        if (address.IsIPv6LinkLocal)
        {
            return Ipv6AddressScope.LinkLocal;
        }

        var bytes = address.GetAddressBytes();

        // fc00::/7 — Unique Local Address (ULA)
        if ((bytes[0] & 0xFE) == 0xFC)
        {
            return Ipv6AddressScope.UniqueLocal;
        }

        // 2001:0000::/32 — Teredo
        if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x00 && bytes[3] == 0x00)
        {
            return Ipv6AddressScope.SpecialOrTunnel;
        }

        // 2001:0db8::/32 — Documentation
        if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0D && bytes[3] == 0xB8)
        {
            return Ipv6AddressScope.SpecialOrTunnel;
        }

        // 2001:0002::/48 — Benchmarking
        if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x00 && bytes[3] == 0x02 && bytes[4] == 0x00 && bytes[5] == 0x00)
        {
            return Ipv6AddressScope.SpecialOrTunnel;
        }

        // 2002::/16 — 6to4
        if (bytes[0] == 0x20 && bytes[1] == 0x02)
        {
            return Ipv6AddressScope.SpecialOrTunnel;
        }

        // 2000::/3 — Global Unicast Address (GUA)
        if ((bytes[0] & 0xE0) == 0x20)
        {
            return Ipv6AddressScope.GlobalUnicast;
        }

        return Ipv6AddressScope.Other;
    }

    public static bool IsPublicIpv4(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var b = address.GetAddressBytes();

        // 0.0.0.0/8 (unspecified / this network)
        if (b[0] == 0) return false;
        // 10.0.0.0/8 (RFC 1918)
        if (b[0] == 10) return false;
        // 100.64.0.0/10 (CGNAT / RFC 6598)
        if (b[0] == 100 && b[1] is >= 64 and <= 127) return false;
        // 127.0.0.0/8 (loopback)
        if (b[0] == 127) return false;
        // 169.254.0.0/16 (link-local)
        if (b[0] == 169 && b[1] == 254) return false;
        // 172.16.0.0/12 (RFC 1918)
        if (b[0] == 172 && b[1] is >= 16 and <= 31) return false;
        // 192.0.0.0/24, 192.0.2.0/24 (IETF / TEST-NET-1)
        if (b[0] == 192 && b[1] == 0 && (b[2] == 0 || b[2] == 2)) return false;
        // 192.168.0.0/16 (RFC 1918)
        if (b[0] == 192 && b[1] == 168) return false;
        // 198.18.0.0/15 (benchmarking), 198.51.100.0/24 (TEST-NET-2)
        if (b[0] == 198 && (b[1] is 18 or 19 || (b[1] == 51 && b[2] == 100))) return false;
        // 203.0.113.0/24 (TEST-NET-3)
        if (b[0] == 203 && b[1] == 0 && b[2] == 113) return false;
        // 224.0.0.0/4 (multicast) & 240.0.0.0/4 (reserved/broadcast)
        if (b[0] >= 224) return false;

        return true;
    }

    public static bool IsEui64InterfaceIdentifier(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        return bytes[11] == 0xFF && bytes[12] == 0xFE;
    }

    public static bool IsVirtualAdapter(string name, string description, NetworkInterfaceType type)
    {
        if (type is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Unknown)
        {
            return true;
        }

        foreach (var keyword in VirtualKeywords)
        {
            if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                description.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
