using System.Net.NetworkInformation;
using Alatau.Tools.DDNS.Networking;
using Xunit;

namespace Alatau.Tools.DDNS.Tests;

public class MacAddressHelperTests
{
    [Theory]
    [InlineData("aa:bb:cc:dd:ee:ff", "AABBCCDDEEFF")]
    [InlineData("AA-BB-CC-DD-EE-FF", "AABBCCDDEEFF")]
    [InlineData("aabb.ccdd.eeff", "AABBCCDDEEFF")]
    [InlineData("aabbccddeeff", "AABBCCDDEEFF")]
    [InlineData("  aa : bb - cc : dd - ee : ff ", "AABBCCDDEEFF")]
    public void TryNormalize_ValidFormats_Succeeds(string input, string expected)
    {
        var ok = MacAddressHelper.TryNormalize(input, out var normalized);
        Assert.True(ok);
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("AA:BB:CC:DD:EE")]
    [InlineData("AA:BB:CC:DD:EE:FF:00")]
    [InlineData("GG:BB:CC:DD:EE:FF")]
    public void TryNormalize_InvalidFormats_Fails(string? input)
    {
        Assert.False(MacAddressHelper.TryNormalize(input, out _));
    }

    [Fact]
    public void FormatNormalized_ReturnsColonSeparatedUppercase()
    {
        Assert.Equal("AA:BB:CC:DD:EE:FF", MacAddressHelper.FormatNormalized("aa-bb-cc-dd-ee-ff"));
    }

    [Fact]
    public void IsValidUnicastMac_ChecksSpecialAddresses()
    {
        Assert.False(MacAddressHelper.IsValidUnicastMac(null));
        Assert.False(MacAddressHelper.IsValidUnicastMac(PhysicalAddress.Parse("00-00-00-00-00-00")));
        Assert.False(MacAddressHelper.IsValidUnicastMac(PhysicalAddress.Parse("FF-FF-FF-FF-FF-FF")));
        Assert.True(MacAddressHelper.IsValidUnicastMac(PhysicalAddress.Parse("10-20-30-40-50-60")));
    }
}
