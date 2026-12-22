using System.Net;
using System.Net.NetworkInformation;
using Alatau.Tools.DDNS.Networking;
using Xunit;

namespace Alatau.Tools.DDNS.Tests;

public class IpAddressClassifierTests
{
    [Theory]
    [InlineData("2408:8256:1234:5678::1", Ipv6AddressScope.GlobalUnicast)]
    [InlineData("2606:4700:4700::1111", Ipv6AddressScope.GlobalUnicast)]
    [InlineData("fe80::1234:5678:9abc:def0", Ipv6AddressScope.LinkLocal)]
    [InlineData("fd12:3456:789a::1", Ipv6AddressScope.UniqueLocal)]
    [InlineData("fc00::1", Ipv6AddressScope.UniqueLocal)]
    [InlineData("::1", Ipv6AddressScope.Loopback)]
    [InlineData("::", Ipv6AddressScope.Unspecified)]
    [InlineData("ff02::1", Ipv6AddressScope.Multicast)]
    [InlineData("2001:0::1", Ipv6AddressScope.SpecialOrTunnel)]
    [InlineData("2001:db8::1", Ipv6AddressScope.SpecialOrTunnel)]
    [InlineData("2002:c000:0201::1", Ipv6AddressScope.SpecialOrTunnel)]
    [InlineData("2001:2::1", Ipv6AddressScope.SpecialOrTunnel)]
    public void ClassifyIpv6_ClassifiesCorrectly(string ipText, Ipv6AddressScope expected)
    {
        var ip = IPAddress.Parse(ipText);
        Assert.Equal(expected, IpAddressClassifier.ClassifyIpv6(ip));
    }

    [Theory]
    [InlineData("1.1.1.1", true)]
    [InlineData("8.8.8.8", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.0.0.1", false)]
    [InlineData("172.16.5.4", false)]
    [InlineData("192.168.1.10", false)]
    [InlineData("169.254.1.2", false)]
    [InlineData("100.64.0.10", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("0.0.0.0", false)]
    public void IsPublicIpv4_FiltersPrivateAndSpecialRanges(string ipText, bool expected)
    {
        var ip = IPAddress.Parse(ipText);
        Assert.Equal(expected, IpAddressClassifier.IsPublicIpv4(ip));
    }

    [Fact]
    public void IsEui64InterfaceIdentifier_DetectsFfFePattern()
    {
        Assert.True(IpAddressClassifier.IsEui64InterfaceIdentifier(IPAddress.Parse("2408:8256:1::1234:56ff:fe78:9abc")));
        Assert.False(IpAddressClassifier.IsEui64InterfaceIdentifier(IPAddress.Parse("2408:8256:1::1234:5678:9abc:def0")));
    }

    [Theory]
    [InlineData("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", NetworkInterfaceType.Ethernet, true)]
    [InlineData("Ethernet", "Intel(R) I225-V", NetworkInterfaceType.Ethernet, false)]
    [InlineData("Loopback Pseudo-Interface 1", "Software Loopback", NetworkInterfaceType.Loopback, true)]
    [InlineData("Tailscale", "Tailscale Tunnel", NetworkInterfaceType.Unknown, true)]
    public void IsVirtualAdapter_IdentifiesVirtualNics(string name, string desc, NetworkInterfaceType type, bool expected)
    {
        Assert.Equal(expected, IpAddressClassifier.IsVirtualAdapter(name, desc, type));
    }
}
