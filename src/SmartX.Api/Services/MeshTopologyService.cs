using SmartX.Core.Analytics;
using SmartX.Core.Contracts;
using SmartX.Core.Mesh;

namespace SmartX.Api.Services;

// Builds the mesh graph from the live fleet on every request, so it never falls out of step
// with the registry. For a few dozen radios that is only a few hundred distance checks.
public sealed class MeshTopologyService(DeviceRegistry registry, TimeProvider clock)
{
    public double RangeMetres => MeshLayout.DefaultRangeMetres;

    public MeshViewDto View()
    {
        (MeshGraph graph, _) = BuildGraph();
        MeshReach reach = graph.BreadthFirstFrom(MeshLayout.GatewayId);
        MeshSpanningTree tree = graph.MinimumSpanningTree(MeshLayout.GatewayId);

        var routed = tree.Links.Select(link => (link.FromId, link.ToId)).ToHashSet();
        var nodes = new List<MeshNodeDto>(graph.VertexCount);
        double starCost = 0d;

        foreach (MeshVertex vertex in graph.Vertices.OrderBy(v => v.IsGateway ? 0 : 1).ThenBy(v => v.Label))
        {
            bool reachable = reach.CanReach(vertex.Id);

            nodes.Add(new MeshNodeDto(
                vertex.Id,
                vertex.Label,
                vertex.Zone,
                vertex.Position.X,
                vertex.Position.Y,
                vertex.IsGateway,
                vertex.IsOnline,
                reachable,
                reach.Hops.TryGetValue(vertex.Id, out int hops) ? hops : -1));

            // Counted only for nodes the mesh can serve, so the two totals compare fairly.
            if (reachable && !vertex.IsGateway)
            {
                starCost += DirectCostToGateway(vertex);
            }
        }

        var links = tree.Links
            .Select(link => new MeshLinkDto(link.FromId, link.ToId, link.Metres, link.PowerCost, true))
            .Concat(graph.Links
                .Where(link => !routed.Contains((link.FromId, link.ToId)))
                .Select(link => new MeshLinkDto(link.FromId, link.ToId, link.Metres, link.PowerCost, false)))
            .ToList();

        return new MeshViewDto(
            nodes,
            links,
            RangeMetres,
            nodes.Count(node => node.IsOnline),
            reach.Visited.Count,
            tree.Unreachable,
            tree.TotalPowerCost,
            Math.Round(starCost, 3),
            clock.GetUtcNow());
    }

    public MeshRouteDto? Route(string macAddress)
    {
        (MeshGraph graph, Dictionary<string, string> labels) = BuildGraph();

        if (!graph.Contains(macAddress))
        {
            return null;
        }

        MeshSpanningTree tree = graph.MinimumSpanningTree(MeshLayout.GatewayId);
        MeshRoute route = graph.RouteToRoot(macAddress, tree);
        MeshVertex vertex = graph.Vertex(macAddress)!;

        var hops = new List<MeshHopDto>(route.Hops.Count);
        string current = macAddress;

        foreach (MeshLink link in route.Hops)
        {
            string next = link.OtherEnd(current);

            hops.Add(new MeshHopDto(
                current,
                labels.GetValueOrDefault(current, current),
                next,
                labels.GetValueOrDefault(next, next),
                link.Metres,
                link.PowerCost));

            current = next;
        }

        return new MeshRouteDto(
            macAddress,
            vertex.Label,
            route.IsReachable,
            hops.Count,
            route.TotalPowerCost,
            Math.Round(DirectCostToGateway(vertex), 3),
            hops);
    }

    public MeshReachDto Reach(string strategy)
    {
        (MeshGraph graph, _) = BuildGraph();
        bool depthFirst = string.Equals(strategy, "dfs", StringComparison.OrdinalIgnoreCase);

        MeshReach reach = depthFirst
            ? graph.DepthFirstFrom(MeshLayout.GatewayId)
            : graph.BreadthFirstFrom(MeshLayout.GatewayId);

        var offline = graph.Vertices
            .Where(vertex => !vertex.IsOnline)
            .Select(vertex => vertex.Id)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new MeshReachDto(
            MeshLayout.GatewayId,
            depthFirst ? "dfs" : "bfs",
            reach.Visited,
            reach.Unreachable,
            offline,
            reach.Hops);
    }

    private static double DirectCostToGateway(MeshVertex vertex)
    {
        double hops = vertex.Position.DistanceTo(MeshLayout.GatewayPosition) / MeshLink.ReferenceMetres;
        return hops * hops;
    }

    private (MeshGraph Graph, Dictionary<string, string> Labels) BuildGraph()
    {
        IReadOnlyList<DeviceLiveState> fleet = registry.LiveStates();
        MeshLayout layout = MeshLayout.For(fleet.Select(device => device.Zone));

        var labels = new Dictionary<string, string>(fleet.Count + 1, StringComparer.OrdinalIgnoreCase)
        {
            [MeshLayout.GatewayId] = "Gateway",
        };

        var vertices = new List<MeshVertex>(fleet.Count + 1)
        {
            new(MeshLayout.GatewayId, "Gateway", "Gateway", MeshLayout.GatewayPosition, true, true),
        };

        foreach (DeviceLiveState device in fleet)
        {
            labels[device.MacAddress] = device.NodeLabel;

            vertices.Add(new MeshVertex(
                device.MacAddress,
                device.NodeLabel,
                device.Zone,
                layout.PositionOf(device.Zone, device.MacAddress),
                IsGateway: false,

                // A node that has gone quiet cannot relay for anyone else either.
                IsOnline: device.Health != NodeHealth.Disconnected));
        }

        return (MeshGraph.Build(vertices, RangeMetres), labels);
    }
}
