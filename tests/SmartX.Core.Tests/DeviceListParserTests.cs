using SmartX.Core.Contracts;
using SmartX.Core.Telemetry;

namespace SmartX.Core.Tests;

// Reading the .txt device lists an operator uploads. A list is typed by hand, so the
// parser has to survive the usual mess: comments, blank lines, extra spaces and the
// occasional bad row.
public sealed class DeviceListParserTests
{
    [Fact]
    public void AFullLineBecomesARegistrationRequest()
    {
        IReadOnlyList<ParsedDeviceLine> lines = DeviceListParser.Parse(
            "A4:CF:12:9B:04:31, SOIL-31, Environmental, Bloubergstrand Farm, Greenhouse 3, Bay A, 500");

        ParsedDeviceLine line = Assert.Single(lines);
        Assert.True(line.IsUsable);

        SensorRegistrationRequest device = line.Device!;
        Assert.Equal("A4:CF:12:9B:04:31", device.MacAddress);
        Assert.Equal("SOIL-31", device.NodeLabel);
        Assert.Equal(SensorCategory.Environmental, device.Category);
        Assert.Equal("Bloubergstrand Farm", device.Facility);
        Assert.Equal("Greenhouse 3", device.Zone);
        Assert.Equal("Bay A", device.SubZone);
        Assert.Equal(500, device.ReportingIntervalMs);
    }

    // The sub-zone and the interval are optional, because most lists will not carry them.
    [Fact]
    public void TheShortestUsableLineIsFiveFields()
    {
        ParsedDeviceLine line = Assert.Single(DeviceListParser.Parse(
            "A4:CF:12:9B:04:31, VALVE-33, Actuator, Farm, Greenhouse 3"));

        Assert.True(line.IsUsable);
        Assert.Null(line.Device!.SubZone);
        Assert.Equal(DeviceListParser.DefaultReportingIntervalMs, line.Device.ReportingIntervalMs);
    }

    [Fact]
    public void CommentsAndBlankLinesAreSkipped()
    {
        IReadOnlyList<ParsedDeviceLine> lines = DeviceListParser.Parse(
            """
            # Smart-X device list

            A4:CF:12:9B:04:31, SOIL-31, Environmental, Farm, Greenhouse 3

              # indented comment
            A4:CF:12:9B:04:32, MTR-32, PowerConsumption, Farm, Substation B
            """);

        Assert.Equal(2, lines.Count);
        Assert.All(lines, line => Assert.True(line.IsUsable));
    }

    // The line numbers are what the operator sees, so they have to match the file rather
    // than the position in the parsed list.
    [Fact]
    public void LineNumbersCountTheFileNotTheDevices()
    {
        IReadOnlyList<ParsedDeviceLine> lines = DeviceListParser.Parse(
            """
            # header

            A4:CF:12:9B:04:31, SOIL-31, Environmental, Farm, Greenhouse 3
            """);

        Assert.Equal(3, Assert.Single(lines).LineNumber);
    }

    [Fact]
    public void ALineWithTooFewFieldsIsReportedRatherThanDropped()
    {
        ParsedDeviceLine line = Assert.Single(DeviceListParser.Parse("A4:CF:12:9B:04:31, SOIL-31"));

        Assert.False(line.IsUsable);
        Assert.Contains("at least 5", line.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnUnknownCategoryIsReportedWithTheOnesThatWork()
    {
        ParsedDeviceLine line = Assert.Single(DeviceListParser.Parse(
            "A4:CF:12:9B:04:31, SOIL-31, Submarine, Farm, Greenhouse 3"));

        Assert.False(line.IsUsable);
        Assert.Contains("Environmental", line.Error, StringComparison.Ordinal);
    }

    // The device list shows "Power Consumption" with a space, so a list copied off the
    // dashboard has to come back in.
    [Theory]
    [InlineData("PowerConsumption")]
    [InlineData("power consumption")]
    [InlineData("Power Consumption")]
    public void TheCategoryIsReadHoweverItIsWritten(string category)
    {
        ParsedDeviceLine line = Assert.Single(DeviceListParser.Parse(
            $"A4:CF:12:9B:04:31, MTR-32, {category}, Farm, Substation B"));

        Assert.True(line.IsUsable);
        Assert.Equal(SensorCategory.PowerConsumption, line.Device!.Category);
    }

    [Fact]
    public void ABadIntervalIsReported()
    {
        ParsedDeviceLine line = Assert.Single(DeviceListParser.Parse(
            "A4:CF:12:9B:04:31, SOIL-31, Environmental, Farm, Greenhouse 3, Bay A, soon"));

        Assert.False(line.IsUsable);
        Assert.Contains("milliseconds", line.Error, StringComparison.OrdinalIgnoreCase);
    }

    // One bad row must not cost the good ones.
    [Fact]
    public void ABadLineDoesNotStopTheRest()
    {
        IReadOnlyList<ParsedDeviceLine> lines = DeviceListParser.Parse(
            """
            A4:CF:12:9B:04:31, SOIL-31, Environmental, Farm, Greenhouse 3
            this line is wrong
            A4:CF:12:9B:04:32, MTR-32, PowerConsumption, Farm, Substation B
            """);

        Assert.Equal(3, lines.Count);
        Assert.Equal(2, lines.Count(line => line.IsUsable));
    }

    [Fact]
    public void AnEmptyFileParsesToNothing()
    {
        Assert.Empty(DeviceListParser.Parse("   \r\n\r\n# only a comment\r\n"));
        Assert.Empty(DeviceListParser.Parse(null));
    }
}
