using SmartX.Core.Contracts;
using SmartX.Core.Telemetry;
using SmartX.Core.Topology;
using SmartX.Api.Services;

namespace SmartX.Api.Endpoints;

// Builds the deployment hierarchy from registered nodes and validates it.
public static class TopologyEndpoints
{
    public static IEndpointRouteBuilder MapTopologyEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/topology").WithTags("Topology");

        group.MapGet("/", (DeviceRegistry registry) =>
        {
            List<TopologyTree> trees = BuildForest(registry.Profiles())
                .Select(tree => new TopologyTree(tree, ZoneValidator.Validate(tree)))
                .ToList();

            return Results.Ok(new TopologyForest(
                trees,
                trees.Sum(t => t.Report.NodeCount),
                trees.Count == 0 ? 0 : trees.Max(t => t.Report.MaxDepth),
                trees.Sum(t => t.Report.ErrorCount),
                trees.Sum(t => t.Report.WarningCount)));
        })
            .WithName("GetTopology")
            .WithSummary("The deployment hierarchy with its validation results.");

        group.MapPost("/validate", (DeploymentNode root, int? maxDepth) =>
            Results.Ok(new TopologyTree(
                root,
                ZoneValidator.Validate(root, maxDepth ?? ZoneValidator.DefaultMaxDepth))))
            .WithName("ValidateTopology")
            .WithSummary("Runs the recursive validator over a supplied tree.");

        return app;
    }

    // Groups the flat list of profiles into one tree per facility.
    // A forest rather than one tree, because nothing sits above Facility in the tier model. A
    // shared root would need a tier of its own, and any tier it could be given would break the
    // containment order the validator checks.
    internal static List<DeploymentNode> BuildForest(IReadOnlyList<SensorProfileDto> profiles)
    {
        var facilities = new Dictionary<string, DeploymentNode>(StringComparer.OrdinalIgnoreCase);
        var zones = new Dictionary<string, DeploymentNode>(StringComparer.OrdinalIgnoreCase);
        var subZones = new Dictionary<string, DeploymentNode>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<DeploymentNode>();

        foreach (SensorProfileDto profile in profiles)
        {
            if (!facilities.TryGetValue(profile.Facility, out DeploymentNode? facility))
            {
                facility = new DeploymentNode($"fac:{profile.Facility}", profile.Facility, DeploymentTier.Facility);
                facilities[profile.Facility] = facility;
                roots.Add(facility);
            }

            string zoneKey = $"{profile.Facility}|{profile.Zone}";
            if (!zones.TryGetValue(zoneKey, out DeploymentNode? zone))
            {
                zone = facility.AddChild(new DeploymentNode($"zone:{zoneKey}", profile.Zone, DeploymentTier.Zone));
                zones[zoneKey] = zone;
            }

            DeploymentNode parent = zone;

            if (!string.IsNullOrWhiteSpace(profile.SubZone))
            {
                string subKey = $"{zoneKey}|{profile.SubZone}";
                if (!subZones.TryGetValue(subKey, out DeploymentNode? subZone))
                {
                    subZone = zone.AddChild(
                        new DeploymentNode($"sub:{subKey}", profile.SubZone, DeploymentTier.SubZone));
                    subZones[subKey] = subZone;
                }

                parent = subZone;
            }

            parent.AddChild(new DeploymentNode($"node:{profile.MacAddress}", profile.NodeLabel, DeploymentTier.Node)
            {
                Device = MacAddress.Parse(profile.MacAddress),
                Category = profile.Category,
            });
        }

        return roots;
    }
}

public sealed record TopologyTree(DeploymentNode Tree, ValidationReport Report);

public sealed record TopologyForest(
    IReadOnlyList<TopologyTree> Trees,
    int TotalElements,
    int DeepestTier,
    int TotalErrors,
    int TotalWarnings);
