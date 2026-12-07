using SmartX.Api.Services;
using SmartX.Core.Contracts;
using SmartX.Core.Mesh;
using SmartX.Core.Telemetry;

namespace SmartX.Core.Tests;

public class MeshTopologyServiceTests
{
    // Zone names in the shape the simulated fleet uses, spread over enough zones to put
    // the layout's ring to work.
    private static readonly string[] Zones =
    [
        "Greenhouse 1", "Greenhouse 2", "Pump House", "North Field", "Packing Shed", "Cold Store",
    ];

    private static string MacFor(int index) => $"A4:CF:12:9B:{index / 256:X2}:{index % 256:X2}";

    private static (DeviceRegistry Registry, MeshTopologyService Mesh) Fleet(int nodes = 24)
    {
        var registry = new DeviceRegistry(TimeSpan.FromSeconds(12));

        for (int i = 0; i < nodes; i++)
        {
            string mac = MacFor(i);

            registry.TryRegister(
                new SensorRegistrationRequest(
                    mac,
                    "Bloubergstrand Farm",
                    Zones[i % Zones.Length],
                    null,
                    $"NODE-{i:D2}",
                    SensorCategory.Environmental,
                    500),
                MacAddress.Parse(mac),
                isSimulated: true,
                out _);
        }

        return (registry, new MeshTopologyService(registry, TimeProvider.System));
    }

    // Takes a node off the air: it has to have reported once, then gone quiet long enough
    // for the sweep to notice.
    private static void SilenceNode(DeviceRegistry registry, string mac)
    {
        DateTimeOffset seen = DateTimeOffset.UtcNow.AddHours(-1);
        registry.Ingest(new TelemetryIngestRequest(mac, SensorCategory.Environmental, 42d, seen), seen);
        registry.Sweep(DateTimeOffset.UtcNow);
    }

    [Fact]
    public void TheSimulatedFleetFormsOneConnectedMesh()
    {
        (_, MeshTopologyService mesh) = Fleet();
        MeshViewDto view = mesh.View();

        // 24 nodes plus the gateway. If the layout and the radio range were mismatched
        // this is where it would show: as islands the gateway cannot reach.
        Assert.Equal(25, view.Nodes.Count);
        Assert.Empty(view.UnreachableIds);
        Assert.Equal(25, view.ReachableCount);
        Assert.All(view.Nodes, node => Assert.True(node.IsReachable, $"{node.Label} was cut off"));
    }

    [Fact]
    public void TheRoutingTreeSpansTheMeshWithoutALoop()
    {
        (_, MeshTopologyService mesh) = Fleet();
        MeshViewDto view = mesh.View();

        Assert.Equal(view.ReachableCount - 1, view.Links.Count(link => link.InSpanningTree));
    }

    [Fact]
    public void RelayingCostsLessPowerThanEveryNodeShoutingAtTheGateway()
    {
        (_, MeshTopologyService mesh) = Fleet();
        MeshViewDto view = mesh.View();

        // The whole argument for a mesh. If this ever inverts, the spanning tree is not
        // being built over power cost.
        Assert.True(
            view.SpanningTreePowerCost < view.StarPowerCost,
            $"mesh cost {view.SpanningTreePowerCost} was not below star cost {view.StarPowerCost}");

        Assert.True(view.PowerSavedPercent > 0d);
    }

    [Fact]
    public void EveryNodeHasSomewhereToSendItsReadings()
    {
        (_, MeshTopologyService mesh) = Fleet();

        foreach (MeshNodeDto node in mesh.View().Nodes.Where(node => !node.IsGateway))
        {
            MeshRouteDto? route = mesh.Route(node.MacAddress);

            Assert.NotNull(route);
            Assert.True(route.IsReachable, $"{node.Label} had no route home");
            Assert.NotEmpty(route.Hops);

            // Nearest the node first, last hop lands on the gateway.
            Assert.Equal(node.MacAddress, route.Hops[0].FromId, ignoreCase: true);
            Assert.Equal(MeshLayout.GatewayId, route.Hops[^1].ToId, ignoreCase: true);
        }
    }

    [Fact]
    public void TheFleetRelaysRatherThanRunningAsAStar()
    {
        (_, MeshTopologyService mesh) = Fleet();

        MeshRouteDto[] routes =
        [
            .. mesh.View().Nodes
                .Where(node => !node.IsGateway)
                .Select(node => mesh.Route(node.MacAddress)!)
        ];

        // A site this size cannot be served from one radio, so the far zones have to hop
        // through the near ones. If every route were a single hop the graph would be a
        // star and the spanning tree would have nothing to do.
        Assert.Contains(routes, route => route.HopCount > 1);
        Assert.True(routes.Max(route => route.HopCount) >= 3, "the mesh never relays more than twice");
    }

    [Fact]
    public void TheTreeMinimisesTheWholeNetworkRatherThanEachNodesOwnPath()
    {
        (_, MeshTopologyService mesh) = Fleet();
        MeshViewDto view = mesh.View();

        MeshNodeDto furthest = view.Nodes
            .Where(node => !node.IsGateway && node.IsReachable)
            .OrderByDescending(node => node.Hops)
            .First();

        MeshRouteDto route = mesh.Route(furthest.MacAddress)!;

        // Easy thing to get wrong about an MST: it minimises the total cost of the links
        // the network keeps powered, not any one node's path home, so a route along the
        // tree can be much longer than the fewest hops that would reach the same node.
        // Shortest paths per node would be Dijkstra's, a different question.
        Assert.True(
            route.HopCount > furthest.Hops,
            $"{furthest.Label} routed in {route.HopCount} hops against {furthest.Hops} by shortest path");

        // What the tree does promise.
        Assert.True(view.SpanningTreePowerCost < view.StarPowerCost);
    }

    [Fact]
    public void ANodeThatGoesQuietIsReportedAsOffTheAir()
    {
        (DeviceRegistry registry, MeshTopologyService mesh) = Fleet();
        string silenced = MacFor(5);

        SilenceNode(registry, silenced);

        MeshViewDto view = mesh.View();
        MeshNodeDto node = view.Nodes.Single(n => string.Equals(n.MacAddress, silenced, StringComparison.OrdinalIgnoreCase));

        Assert.False(node.IsOnline);
        Assert.False(node.IsReachable);
        Assert.Contains(silenced, view.UnreachableIds, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(24, view.OnlineCount);
    }

    [Fact]
    public void TheRestOfTheMeshRoutesAroundTheNodeThatWentQuiet()
    {
        (DeviceRegistry registry, MeshTopologyService mesh) = Fleet();
        SilenceNode(registry, MacFor(5));

        MeshViewDto view = mesh.View();

        // One radio down should cost that radio, not the fleet. Everything still on the
        // air keeps a path home, which is the self-healing the specification describes.
        foreach (MeshNodeDto node in view.Nodes.Where(node => node.IsOnline))
        {
            Assert.True(node.IsReachable, $"{node.Label} lost its path when one node went quiet");
        }
    }

    [Fact]
    public void BothTraversalsAccountForTheSameRadios()
    {
        (DeviceRegistry registry, MeshTopologyService mesh) = Fleet();
        SilenceNode(registry, MacFor(11));

        MeshReachDto breadth = mesh.Reach("bfs");
        MeshReachDto depth = mesh.Reach("dfs");

        Assert.Equal("bfs", breadth.Strategy);
        Assert.Equal("dfs", depth.Strategy);
        Assert.Equal(breadth.Visited.Order(), depth.Visited.Order());
        Assert.Equal(breadth.Unreachable.Order(), depth.Unreachable.Order());
        Assert.Single(breadth.OfflineIds);
    }

    [Fact]
    public void TheWalkSaysHowFarFromTheGatewayItFoundEachNode()
    {
        (_, MeshTopologyService mesh) = Fleet();

        MeshReachDto breadth = mesh.Reach("bfs");
        MeshReachDto depth = mesh.Reach("dfs");

        Assert.Equal(0, breadth.Depth[MeshLayout.GatewayId]);
        Assert.Equal(breadth.Visited.Count, breadth.Depth.Count);

        // Breadth-first finishes each ring before starting the next, so the depth never
        // drops in the order it visits. Depth-first follows a branch out instead, which
        // can only take it as deep or deeper.
        int[] rings = [.. breadth.Visited.Select(id => breadth.Depth[id])];

        Assert.Equal(rings.Order(), rings);
        Assert.True(depth.Visited.Max(id => depth.Depth[id]) >= rings.Max());
    }

    [Fact]
    public void AnUnknownAddressHasNoRoute()
    {
        (_, MeshTopologyService mesh) = Fleet();

        Assert.Null(mesh.Route("FF:FF:FF:FF:FF:FF"));
    }

    [Fact]
    public void TheGatewayRoutesToItselfInNoHops()
    {
        (_, MeshTopologyService mesh) = Fleet();

        MeshRouteDto? route = mesh.Route(MeshLayout.GatewayId);

        Assert.NotNull(route);
        Assert.True(route.IsReachable);
        Assert.Empty(route.Hops);
    }

    [Fact]
    public void AnEmptyFleetIsJustTheGateway()
    {
        (_, MeshTopologyService mesh) = Fleet(nodes: 0);
        MeshViewDto view = mesh.View();

        MeshNodeDto only = Assert.Single(view.Nodes);
        Assert.True(only.IsGateway);
        Assert.Empty(view.Links);
        Assert.Equal(0d, view.StarPowerCost);
        Assert.Equal(0d, view.PowerSavedPercent);
    }

    [Fact]
    public void ANodeKeepsItsPlaceOnThePlanAsTheFleetGrows()
    {
        (DeviceRegistry registry, MeshTopologyService mesh) = Fleet(nodes: 6);
        string watched = MacFor(2);

        MeshNodeDto before = mesh.View().Nodes.Single(n => string.Equals(n.MacAddress, watched, StringComparison.OrdinalIgnoreCase));

        // Another node registers into a zone that already exists, so the ring does not
        // move. The watched node should not have shifted either.
        string added = MacFor(99);
        registry.TryRegister(
            new SensorRegistrationRequest(
                added, "Bloubergstrand Farm", Zones[0], null, "NODE-99", SensorCategory.Environmental, 500),
            MacAddress.Parse(added),
            isSimulated: true,
            out _);

        MeshNodeDto after = mesh.View().Nodes.Single(n => string.Equals(n.MacAddress, watched, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(before.X, after.X);
        Assert.Equal(before.Y, after.Y);
    }
}
