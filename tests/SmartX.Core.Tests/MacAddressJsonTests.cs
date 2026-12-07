using System.Text.Json;
using SmartX.Core.Telemetry;
using SmartX.Core.Topology;

namespace SmartX.Core.Tests;

// Pins the wire format for MAC addresses. The default struct serialisation could not read them
// back, so every address reached the client as all zeros.
public sealed class MacAddressJsonTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void SerialisesAsACanonicalString()
    {
        MacAddress address = MacAddress.Parse("a4-cf-12-9b-04-7e");

        Assert.Equal("\"A4:CF:12:9B:04:7E\"", JsonSerializer.Serialize(address, Web));
    }

    [Fact]
    public void RoundTripsThroughJson()
    {
        MacAddress original = MacAddress.Parse("A4:CF:12:9B:04:7E");

        string json = JsonSerializer.Serialize(original, Web);
        MacAddress restored = JsonSerializer.Deserialize<MacAddress>(json, Web);

        Assert.Equal(original, restored);
    }

    [Theory]
    [InlineData("\"A4:CF:12:9B:04:7E\"")]
    [InlineData("\"a4cf129b047e\"")]
    [InlineData("\"A4-CF-12-9B-04-7E\"")]
    public void ReadsEveryAcceptedTextForm(string json)
    {
        Assert.Equal(MacAddress.Parse("A4:CF:12:9B:04:7E"), JsonSerializer.Deserialize<MacAddress>(json, Web));
    }

    [Fact]
    public void NullBecomesTheEmptyAddress()
    {
        Assert.True(JsonSerializer.Deserialize<MacAddress>("null", Web).IsEmpty);
    }

    [Fact]
    public void MalformedTextIsRejected()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MacAddress>("\"nonsense\"", Web));
    }

    [Fact]
    public void NonStringTokenIsRejected()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MacAddress>("12345", Web));
    }

    // The case that actually broke: a nullable address nested inside the deployment tree the
    // topology endpoint returns.
    [Fact]
    public void SurvivesRoundTripInsideADeploymentTree()
    {
        var facility = new DeploymentNode("fac-a", "Facility A", DeploymentTier.Facility);
        facility.AddChild(new DeploymentNode("n1", "Probe 1", DeploymentTier.Node)
        {
            Device = MacAddress.Parse("A4:CF:12:9B:04:7E"),
            Category = SensorCategory.Environmental,
        });

        string json = JsonSerializer.Serialize(facility, Web);
        DeploymentNode? restored = JsonSerializer.Deserialize<DeploymentNode>(json, Web);

        Assert.NotNull(restored);
        Assert.Single(restored.Children);
        Assert.Equal(MacAddress.Parse("A4:CF:12:9B:04:7E"), restored.Children[0].Device);
        Assert.False(restored.Children[0].Device!.Value.IsEmpty);
    }

    [Fact]
    public void WorksAsADictionaryKey()
    {
        var registry = new Dictionary<MacAddress, string>
        {
            [MacAddress.Parse("A4:CF:12:9B:04:7E")] = "probe-7",
        };

        string json = JsonSerializer.Serialize(registry, Web);
        Assert.Contains("A4:CF:12:9B:04:7E", json, StringComparison.Ordinal);

        Dictionary<MacAddress, string>? restored =
            JsonSerializer.Deserialize<Dictionary<MacAddress, string>>(json, Web);

        Assert.NotNull(restored);
        Assert.Equal("probe-7", restored[MacAddress.Parse("A4:CF:12:9B:04:7E")]);
    }
}
