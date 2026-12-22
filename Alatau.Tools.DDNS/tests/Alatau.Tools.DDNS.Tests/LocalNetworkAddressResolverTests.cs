using System.Net;
using System.Net.NetworkInformation;
using Alatau.Tools.DDNS.Networking;
using Xunit;

namespace Alatau.Tools.DDNS.Tests;

public class LocalNetworkAddressResolverTests
{
    private static NetworkInterfaceSnapshot CreateNic(
        string name,
        string mac,
        bool isVirtual,
        OperationalStatus status,
        NetworkInterfaceType type,
        params UnicastAddressSnapshot[] addresses) =>
        new(name, name, type, status, mac, MacAddressHelper.Normalize(mac), isVirtual, addresses);

    [Fact]
    public void SelectIpv6_AutoMode_IgnoresVirtualLinkLocalUlaDeprecatedAndTemporary()
    {
        var interfaces = new[]
        {
            CreateNic(
                "vEthernet (WSL)",
                "00:15:5D:01:02:03",
                isVirtual: true,
                OperationalStatus.Up,
                NetworkInterfaceType.Ethernet,
                new UnicastAddressSnapshot(IPAddress.Parse("2408:8256:9999::1"), SuffixOrigin.LinkLayerAddress, PrefixOrigin.RouterAdvertisement, 3600, 7200)),
            CreateNic(
                "Ethernet",
                "10:20:30:40:50:60",
                isVirtual: false,
                OperationalStatus.Up,
                NetworkInterfaceType.Ethernet,
                new UnicastAddressSnapshot(IPAddress.Parse("fe80::1020:30ff:fe40:5060"), SuffixOrigin.LinkLayerAddress, PrefixOrigin.WellKnown, 3600, 7200),
                new UnicastAddressSnapshot(IPAddress.Parse("fd00::1234"), SuffixOrigin.Manual, PrefixOrigin.Manual, 3600, 7200),
                new UnicastAddressSnapshot(IPAddress.Parse("2408:8256:1::dead"), SuffixOrigin.LinkLayerAddress, PrefixOrigin.RouterAdvertisement, 0, 7200),
                new UnicastAddressSnapshot(IPAddress.Parse("2408:8256:1::aaaa"), SuffixOrigin.Random, PrefixOrigin.RouterAdvertisement, 3600, 7200),
                new UnicastAddressSnapshot(IPAddress.Parse("2408:8256:1::1020:30ff:fe40:5060"), SuffixOrigin.LinkLayerAddress, PrefixOrigin.RouterAdvertisement, 3600, 7200))
        };

        var result = LocalNetworkAddressResolver.SelectIpv6(interfaces, null, null, preferTemporary: false, out var diagnostic);

        Assert.Null(diagnostic);
        Assert.NotNull(result);
        Assert.Equal("Ethernet", result!.Interface.Name);
        Assert.Equal(IPAddress.Parse("2408:8256:1::1020:30ff:fe40:5060"), result.Address);
    }

    [Fact]
    public void SelectIpv6_ByMac_MatchesIgnoringCaseAndDelimiter()
    {
        var interfaces = new[]
        {
            CreateNic(
                "NIC1",
                "AA:BB:CC:11:22:33",
                isVirtual: false,
                OperationalStatus.Up,
                NetworkInterfaceType.Ethernet,
                new UnicastAddressSnapshot(IPAddress.Parse("2408:8256:1::1"), SuffixOrigin.LinkLayerAddress, PrefixOrigin.RouterAdvertisement, 3600, 7200)),
            CreateNic(
                "NIC2",
                "DD:EE:FF:44:55:66",
                isVirtual: false,
                OperationalStatus.Up,
                NetworkInterfaceType.Ethernet,
                new UnicastAddressSnapshot(IPAddress.Parse("2408:8256:2::2"), SuffixOrigin.LinkLayerAddress, PrefixOrigin.RouterAdvertisement, 3600, 7200))
        };

        var result = LocalNetworkAddressResolver.SelectIpv6(interfaces, "dd-ee-ff-44-55-66", null, preferTemporary: false, out var diagnostic);

        Assert.Null(diagnostic);
        Assert.NotNull(result);
        Assert.Equal("NIC2", result!.Interface.Name);
        Assert.Equal(IPAddress.Parse("2408:8256:2::2"), result.Address);
    }

    [Fact]
    public void SelectIpv6_ByMac_NotFound_ReturnsDiagnostic()
    {
        var interfaces = new[]
        {
            CreateNic(
                "NIC1",
                "AA:BB:CC:11:22:33",
                isVirtual: false,
                OperationalStatus.Up,
                NetworkInterfaceType.Ethernet,
                new UnicastAddressSnapshot(IPAddress.Parse("2408:8256:1::1"), SuffixOrigin.LinkLayerAddress, PrefixOrigin.RouterAdvertisement, 3600, 7200))
        };

        var result = LocalNetworkAddressResolver.SelectIpv6(interfaces, "99:88:77:66:55:44", null, preferTemporary: false, out var diagnostic);

        Assert.Null(result);
        Assert.Contains("99:88:77:66:55:44", diagnostic);
    }

    [Fact]
    public void SelectIpv6_PreferTemporary_SelectsRandomSuffix()
    {
        var interfaces = new[]
        {
            CreateNic(
                "Ethernet",
                "10:20:30:40:50:60",
                isVirtual: false,
                OperationalStatus.Up,
                NetworkInterfaceType.Ethernet,
                new UnicastAddressSnapshot(IPAddress.Parse("2408:8256:1::1111"), SuffixOrigin.LinkLayerAddress, PrefixOrigin.RouterAdvertisement, 3600, 7200),
                new UnicastAddressSnapshot(IPAddress.Parse("2408:8256:1::2222"), SuffixOrigin.Random, PrefixOrigin.RouterAdvertisement, 1800, 7200))
        };

        var result = LocalNetworkAddressResolver.SelectIpv6(interfaces, null, null, preferTemporary: true, out var diagnostic);

        Assert.Null(diagnostic);
        Assert.NotNull(result);
        Assert.Equal(IPAddress.Parse("2408:8256:1::2222"), result!.Address);
    }
}
