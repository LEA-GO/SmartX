using SmartX.Core.Telemetry;
using SmartX.Core.Topology;

namespace SmartX.Core.Tests;

public sealed class ZoneValidatorTests
{
    private static DeploymentNode Node(string id, string mac) =>
        new(id, id, DeploymentTier.Node)
        {
            Device = MacAddress.Parse(mac),
            Category = SensorCategory.Environmental,
        };

    // The example from the specification: Facility A -> Zone 1 -> Sub-Zone B -> node.
    private static DeploymentNode ValidTree()
    {
        var facility = new DeploymentNode("fac-a", "Facility A", DeploymentTier.Facility);
        DeploymentNode zone = facility.AddChild(new DeploymentNode("zone-1", "Zone 1", DeploymentTier.Zone));
        DeploymentNode subZone = zone.AddChild(new DeploymentNode("sub-b", "Sub-Zone B", DeploymentTier.SubZone));

        subZone.AddChild(Node("probe-7", "A4:CF:12:9B:04:7E"));
        subZone.AddChild(Node("meter-2", "A4:CF:12:9B:04:02"));

        return facility;
    }

    [Fact]
    public void ValidTreeProducesNoErrors()
    {
        ValidationReport report = ZoneValidator.Validate(ValidTree());

        Assert.True(report.IsValid);
        Assert.Equal(0, report.ErrorCount);
        Assert.Equal(5, report.NodeCount);
        Assert.Equal(4, report.MaxDepth);
        Assert.Equal(2, report.DeviceCount);
    }

    [Fact]
    public void ValidateRejectsNull() =>
        Assert.Throws<ArgumentNullException>(() => ZoneValidator.Validate(null!));

    // The base case: a single leaf is walked once and the recursion stops.
    [Fact]
    public void SingleLeafStopsImmediately()
    {
        ValidationReport report = ZoneValidator.Validate(Node("probe-1", "A4:CF:12:9B:04:7E"));

        Assert.Equal(1, report.NodeCount);
        Assert.Equal(1, report.MaxDepth);
        Assert.Equal(1, report.DeviceCount);
        Assert.True(report.IsValid);
    }

    // The guard that matters most: a very deep tree must produce a report rather than a
    // StackOverflowException, which cannot be caught.
    [Fact]
    public void VeryDeepTreeIsReportedRatherThanCrashing()
    {
        var root = new DeploymentNode("root", "Facility A", DeploymentTier.Facility);
        DeploymentNode cursor = root;

        for (int i = 0; i < 5_000; i++)
        {
            cursor = cursor.AddChild(new DeploymentNode($"z{i}", $"Zone {i}", DeploymentTier.Zone));
        }

        ValidationReport report = ZoneValidator.Validate(root, maxDepth: 32);

        Assert.False(report.IsValid);
        Assert.Contains(report.Issues, i => i.Code == "DEPTH_EXCEEDED");
        Assert.True(report.MaxDepth <= 32);
    }

    [Fact]
    public void CycleIsDetectedAndNotFollowed()
    {
        var facility = new DeploymentNode("fac-a", "Facility A", DeploymentTier.Facility);
        DeploymentNode zone = facility.AddChild(new DeploymentNode("zone-1", "Zone 1", DeploymentTier.Zone));
        DeploymentNode sub = zone.AddChild(new DeploymentNode("sub-b", "Sub-Zone B", DeploymentTier.SubZone));

        sub.Children.Add(zone);

        ValidationReport report = ZoneValidator.Validate(facility);

        Assert.Contains(report.Issues, i => i.Code == "CYCLE");
        Assert.DoesNotContain(report.Issues, i => i.Code == "DEPTH_EXCEEDED");
    }

    // Two different elements sharing an id are a naming fault, not a cycle. The two are kept
    // apart by comparing elements by reference.
    [Fact]
    public void DuplicateIdentifiersAreReportedSeparatelyFromCycles()
    {
        var facility = new DeploymentNode("fac-a", "Facility A", DeploymentTier.Facility);
        facility.AddChild(new DeploymentNode("dup", "Zone 1", DeploymentTier.Zone))
                .AddChild(Node("dup", "A4:CF:12:9B:04:01"));

        ValidationReport report = ZoneValidator.Validate(facility);

        Assert.Contains(report.Issues, i => i.Code == "DUPLICATE_ID");
        Assert.DoesNotContain(report.Issues, i => i.Code == "CYCLE");
    }

    [Fact]
    public void TheSameDeviceInTwoPlacesIsReported()
    {
        var facility = new DeploymentNode("fac-a", "Facility A", DeploymentTier.Facility);
        DeploymentNode zone = facility.AddChild(new DeploymentNode("z1", "Zone 1", DeploymentTier.Zone));
        zone.AddChild(Node("n1", "A4:CF:12:9B:04:7E"));
        zone.AddChild(Node("n2", "A4:CF:12:9B:04:7E"));

        Assert.Contains(ZoneValidator.Validate(facility).Issues, i => i.Code == "DUPLICATE_DEVICE");
    }

    // Containment has to descend: a Zone cannot contain a Facility.
    [Fact]
    public void TierInversionIsReported()
    {
        var facility = new DeploymentNode("fac-a", "Facility A", DeploymentTier.Facility);
        DeploymentNode zone = facility.AddChild(new DeploymentNode("z1", "Zone 1", DeploymentTier.Zone));
        zone.AddChild(new DeploymentNode("fac-b", "Facility B", DeploymentTier.Facility));

        Assert.Contains(ZoneValidator.Validate(facility).Issues, i => i.Code == "TIER_INVERSION");
    }

    [Fact]
    public void NodeWithNoDeviceIsReported()
    {
        var facility = new DeploymentNode("fac-a", "Facility A", DeploymentTier.Facility);
        facility.AddChild(new DeploymentNode("n1", "Probe 1", DeploymentTier.Node));

        Assert.Contains(ZoneValidator.Validate(facility).Issues, i => i.Code == "UNBOUND_NODE");
    }

    [Fact]
    public void ZoneWithNoNodesIsAWarningNotAnError()
    {
        var facility = new DeploymentNode("fac-a", "Facility A", DeploymentTier.Facility);
        facility.AddChild(new DeploymentNode("z1", "Zone 1", DeploymentTier.Zone));

        ValidationReport report = ZoneValidator.Validate(facility);

        Assert.Contains(report.Issues, i => i.Code == "EMPTY_CONTAINER");
        Assert.True(report.IsValid);
        Assert.Equal(1, report.WarningCount);
    }

    // Breadcrumbs must survive the unwind, so every issue points somewhere real.
    [Fact]
    public void IssuePathsAreFullBreadcrumbs()
    {
        var facility = new DeploymentNode("fac-a", "Facility A", DeploymentTier.Facility);
        DeploymentNode zone = facility.AddChild(new DeploymentNode("z1", "Zone 1", DeploymentTier.Zone));
        DeploymentNode sub = zone.AddChild(new DeploymentNode("sub-b", "Sub-Zone B", DeploymentTier.SubZone));
        sub.AddChild(new DeploymentNode("n1", "Probe 1", DeploymentTier.Node));

        ValidationIssue issue = Assert.Single(
            ZoneValidator.Validate(facility).Issues, i => i.Code == "UNBOUND_NODE");

        Assert.Equal("Facility A / Zone 1 / Sub-Zone B / Probe 1", issue.Path);
    }

    [Fact]
    public void NonPositiveMaxDepthFallsBackToTheDefault()
    {
        ValidationReport report = ZoneValidator.Validate(ValidTree(), maxDepth: 0);

        Assert.True(report.IsValid);
        Assert.DoesNotContain(report.Issues, i => i.Code == "DEPTH_EXCEEDED");
    }
}
