using SmartX.Core.Telemetry;

namespace SmartX.Core.Tests;

public sealed class MacAddressTests
{
    [Theory]
    [InlineData("A4:CF:12:9B:04:7E")]
    [InlineData("a4:cf:12:9b:04:7e")]
    [InlineData("A4-CF-12-9B-04-7E")]
    [InlineData("A4CF129B047E")]
    [InlineData("  A4:CF:12:9B:04:7E  ")]
    public void TryParse_AcceptsEveryFormAndNormalises(string text)
    {
        Assert.True(MacAddress.TryParse(text, out MacAddress address));
        Assert.Equal("A4:CF:12:9B:04:7E", address.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("A4:CF:12:9B:04")]
    [InlineData("A4:CF:12:9B:04:7E:11")]
    [InlineData("A4:CF:12:9B:04:ZZ")]
    [InlineData("A4:CF-12:9B:04:7E")]
    [InlineData("A4:C:F12:9B:04:7E")]
    [InlineData("A4CF129B047")]
    public void TryParse_RejectsMalformedInput(string text)
    {
        Assert.False(MacAddress.TryParse(text, out MacAddress address));
        Assert.True(address.IsEmpty);
    }

    [Fact]
    public void TryParse_RejectsNull() => Assert.False(MacAddress.TryParse(null, out _));

    [Fact]
    public void Parse_ThrowsOnMalformedInput() =>
        Assert.Throws<FormatException>(() => MacAddress.Parse("not-a-mac"));

    [Theory]
    [InlineData("C", "A4:CF:12:9B:04:7E")]
    [InlineData("D", "A4-CF-12-9B-04-7E")]
    [InlineData("N", "A4CF129B047E")]
    public void ToString_HonoursEachFormat(string format, string expected) =>
        Assert.Equal(expected, MacAddress.Parse("A4:CF:12:9B:04:7E").ToString(format, null));

    [Fact]
    public void ToString_RejectsUnknownFormat() =>
        Assert.Throws<FormatException>(() => MacAddress.Parse("A4:CF:12:9B:04:7E").ToString("Q", null));

    // Equal addresses must hash equally, otherwise the device registry loses lookups.
    [Fact]
    public void EqualAddressesShareAHashCode()
    {
        MacAddress left = MacAddress.Parse("A4:CF:12:9B:04:7E");
        MacAddress right = MacAddress.Parse("a4-cf-12-9b-04-7e");

        Assert.True(left == right);
        Assert.True(left.Equals(right));
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    [Fact]
    public void DifferentAddressesCompareAndOrderCorrectly()
    {
        MacAddress left = MacAddress.Parse("A4:CF:12:9B:04:7E");
        MacAddress right = MacAddress.Parse("A4:CF:12:9B:04:7F");

        Assert.True(left != right);
        Assert.True(left < right);
        Assert.True(right > left);
        Assert.True(left <= right);
        Assert.False(left >= right);
    }

    [Fact]
    public void WorksAsADictionaryKeyAcrossFormats()
    {
        var registry = new Dictionary<MacAddress, string>
        {
            [MacAddress.Parse("A4:CF:12:9B:04:7E")] = "probe-7",
        };

        Assert.True(registry.TryGetValue(MacAddress.Parse("a4cf129b047e"), out string? label));
        Assert.Equal("probe-7", label);
    }

    // The low bit of the first octet is the multicast flag.
    [Theory]
    [InlineData("01:00:5E:00:00:FB", true)]
    [InlineData("A4:CF:12:9B:04:7E", false)]
    public void IsMulticast_ReadsTheLowBit(string text, bool expected) =>
        Assert.Equal(expected, MacAddress.Parse(text).IsMulticast);

    [Fact]
    public void GetOctet_ReturnsOctetsMostSignificantFirst()
    {
        MacAddress address = MacAddress.Parse("A4:CF:12:9B:04:7E");

        Assert.Equal(0xA4, address.GetOctet(0));
        Assert.Equal(0x7E, address.GetOctet(5));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    public void GetOctet_RejectsOutOfRangeIndex(int index) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => MacAddress.Parse("A4:CF:12:9B:04:7E").GetOctet(index));

    [Fact]
    public void FromOctets_RejectsWrongLength() =>
        Assert.Throws<ArgumentException>(() => MacAddress.FromOctets([0x01, 0x02, 0x03]));
}
