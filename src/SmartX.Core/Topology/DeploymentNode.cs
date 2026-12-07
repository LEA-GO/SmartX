using SmartX.Core.Telemetry;

namespace SmartX.Core.Topology;

// Where an element sits in the hierarchy. The values ascend with depth so the validator can
// check containment order by comparing them.
public enum DeploymentTier
{
    Facility = 0,
    Zone = 1,
    SubZone = 2,
    Node = 3,
}

// One element of a deployment profile, forming the tree Facility A -> Zone 1 -> Sub-Zone B ->
// node.
public sealed class DeploymentNode
{
    public DeploymentNode(string id, string name, DeploymentTier tier)
    {
        Id = id;
        Name = name;
        Tier = tier;
    }

    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public DeploymentTier Tier { get; set; }

    // The device assigned to this element. Only a Node tier element has one.
    public MacAddress? Device { get; set; }

    public SensorCategory? Category { get; set; }

    public List<DeploymentNode> Children { get; init; } = [];

    public bool IsLeaf => Children.Count == 0;

    public DeploymentNode AddChild(DeploymentNode child)
    {
        Children.Add(child);
        return child;
    }

    public override string ToString() => $"{Tier}:{Name}";
}
