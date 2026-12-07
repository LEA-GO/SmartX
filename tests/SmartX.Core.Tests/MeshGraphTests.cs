using SmartX.Core.Mesh;

namespace SmartX.Core.Tests;

public class MeshGraphTests
{
    private static MeshVertex Radio(string id, double x, double y, bool online = true, bool gateway = false) =>
        new(id, id, "Zone A", new MeshPoint(x, y), gateway, online);

    // Gateway, a relay halfway out and a node at the far end, all on one line.
    //
    //   G ----20m---- R ----20m---- F
    //   \-------------40m-----------/
    private static MeshGraph RelayLine(bool relayOnline = true) =>
        MeshGraph.Build(
            [
                Radio("gateway", 0, 0, gateway: true),
                Radio("relay", 20, 0, online: relayOnline),
                Radio("far", 40, 0),
            ],
            rangeMetres: 45);

    [Fact]
    public void RadiosInRangeAreLinkedAndThoseBeyondItAreNot()
    {
        MeshGraph graph = MeshGraph.Build(
            [Radio("a", 0, 0), Radio("b", 10, 0), Radio("c", 100, 0)],
            rangeMetres: 25);

        Assert.Equal(3, graph.VertexCount);
        MeshLink only = Assert.Single(graph.Links);
        Assert.True(only.Touches("a"));
        Assert.True(only.Touches("b"));
        Assert.Empty(graph.LinksAt("c"));
    }

    [Fact]
    public void ALinkIsListedOnceButReachableFromBothEnds()
    {
        MeshGraph graph = MeshGraph.Build([Radio("a", 0, 0), Radio("b", 10, 0)], rangeMetres: 25);

        Assert.Single(graph.Links);
        Assert.Single(graph.LinksAt("a"));
        Assert.Single(graph.LinksAt("b"));
    }

    [Fact]
    public void PowerCostGrowsWithTheSquareOfTheDistance()
    {
        MeshGraph graph = MeshGraph.Build([Radio("a", 0, 0), Radio("b", 20, 0)], rangeMetres: 50);

        MeshLink link = Assert.Single(graph.Links);

        Assert.Equal(20d, link.Metres, 2);

        // Twice the reference ten metres, so four times the power.
        Assert.Equal(4d, link.PowerCost, 3);
    }

    [Fact]
    public void BreadthFirstReachesEveryConnectedRadioAndCountsTheHops()
    {
        MeshReach reach = RelayLine().BreadthFirstFrom("gateway");

        Assert.Equal(3, reach.Visited.Count);
        Assert.Equal(0, reach.Hops["gateway"]);
        Assert.Equal(1, reach.Hops["relay"]);

        // "far" is within 40 m of the gateway, so it is one hop even though the cheap
        // route home runs through the relay. Hop count is not power cost.
        Assert.Equal(1, reach.Hops["far"]);
        Assert.Empty(reach.Unreachable);
    }

    [Fact]
    public void ARadioThatGoesOffTheAirIsNotWalkedThrough()
    {
        MeshGraph graph = MeshGraph.Build(
            [
                Radio("gateway", 0, 0, gateway: true),
                Radio("relay", 20, 0, online: false),
                Radio("far", 40, 0),
            ],
            rangeMetres: 25);

        MeshReach reach = graph.BreadthFirstFrom("gateway");

        // The only path to "far" ran through the relay, so losing one radio takes two
        // nodes off the map. That pair is what an operator needs to see.
        Assert.Equal(["gateway"], reach.Visited);
        Assert.Equal(["far", "relay"], reach.Unreachable);
        Assert.False(reach.CanReach("far"));
    }

    [Fact]
    public void TheMeshHealsWhenAnotherPathExists()
    {
        // A square: the gateway can reach "far" either way round, so losing one corner
        // costs a detour rather than the node.
        MeshGraph graph = MeshGraph.Build(
            [
                Radio("gateway", 0, 0, gateway: true),
                Radio("north", 0, 20, online: false),
                Radio("south", 20, 0),
                Radio("far", 20, 20),
            ],
            rangeMetres: 25);

        MeshReach reach = graph.BreadthFirstFrom("gateway");

        Assert.True(reach.CanReach("far"));
        Assert.Equal(2, reach.Hops["far"]);
        Assert.Equal("south", reach.CameFrom["far"]);
        Assert.Equal(["north"], reach.Unreachable);
    }

    [Fact]
    public void DepthFirstReachesTheSameRadiosAsBreadthFirst()
    {
        MeshGraph graph = MeshGraph.Build(
            [
                Radio("gateway", 0, 0, gateway: true),
                Radio("b", 15, 0),
                Radio("c", 30, 0),
                Radio("d", 45, 0),
                Radio("island", 400, 400),
            ],
            rangeMetres: 20);

        MeshReach breadth = graph.BreadthFirstFrom("gateway");
        MeshReach depth = graph.DepthFirstFrom("gateway");

        Assert.Equal(breadth.Visited.Order(), depth.Visited.Order());
        Assert.Equal(["island"], breadth.Unreachable);
        Assert.Equal(["island"], depth.Unreachable);
    }

    [Fact]
    public void BreadthFirstFinishesEachRingWhileDepthFirstFollowsOneBranchToTheEnd()
    {
        // Two branches off the gateway, two radios each, out of range of each other.
        MeshGraph graph = MeshGraph.Build(
            [
                Radio("gateway", 0, 0, gateway: true),
                Radio("a1", 10, 0),
                Radio("a2", 20, 0),
                Radio("b1", 0, 12),
                Radio("b2", 0, 24),
            ],
            rangeMetres: 15);

        Assert.Equal(["gateway", "a1", "b1", "a2", "b2"], graph.BreadthFirstFrom("gateway").Visited);
        Assert.Equal(["gateway", "a1", "a2", "b1", "b2"], graph.DepthFirstFrom("gateway").Visited);
    }

    [Fact]
    public void DepthFirstReachesANodeThroughTheBranchItIsWalking()
    {
        // "far" can hear the gateway, so breadth-first finds it in one hop. Depth-first goes
        // down the cheaper link to the relay first and finds "far" from there. Marking nodes
        // when they are pushed would give the BFS answer here instead.
        MeshGraph graph = RelayLine();

        MeshReach breadth = graph.BreadthFirstFrom("gateway");
        MeshReach depth = graph.DepthFirstFrom("gateway");

        Assert.Equal(["gateway", "relay", "far"], depth.Visited);
        Assert.Equal("relay", depth.CameFrom["far"]);
        Assert.Equal(2, depth.Hops["far"]);

        Assert.Equal("gateway", breadth.CameFrom["far"]);
        Assert.Equal(1, breadth.Hops["far"]);
    }

    [Fact]
    public void WalkingFromARadioThatIsOffTheAirReachesNothing()
    {
        MeshReach reach = RelayLine(relayOnline: false).BreadthFirstFrom("relay");

        Assert.Empty(reach.Visited);
        Assert.Equal(3, reach.Unreachable.Count);
    }

    [Fact]
    public void WalkingFromAnUnknownRadioReachesNothing()
    {
        Assert.Empty(RelayLine().BreadthFirstFrom("nobody").Visited);
    }

    [Fact]
    public void TheSpanningTreeRelaysRatherThanShoutingAcrossTheSite()
    {
        MeshSpanningTree tree = RelayLine().MinimumSpanningTree("gateway");

        // Three radios need two links. Two 20 m hops cost 4 each; the single 40 m hop
        // would cost 16, so relaying costs half as much and the tree takes it.
        Assert.Equal(2, tree.Links.Count);
        Assert.Equal(8d, tree.TotalPowerCost, 3);
        Assert.DoesNotContain(tree.Links, link => link.Metres > 25d);

        Assert.Equal("gateway", tree.CameFrom["relay"]);
        Assert.Equal("relay", tree.CameFrom["far"]);
    }

    [Fact]
    public void TheSpanningTreeJoinsEveryReachableRadioWithoutALoop()
    {
        var random = new Random(7312);
        var radios = new List<MeshVertex> { Radio("gateway", 0, 0, gateway: true) };

        for (int i = 0; i < 40; i++)
        {
            radios.Add(Radio($"n{i}", random.Next(-60, 60), random.Next(-60, 60)));
        }

        MeshGraph graph = MeshGraph.Build(radios, rangeMetres: 30);
        MeshReach reach = graph.BreadthFirstFrom("gateway");
        MeshSpanningTree tree = graph.MinimumSpanningTree("gateway");

        // A tree over v vertices has exactly v-1 edges: enough to connect them, one fewer
        // than would close a loop.
        Assert.Equal(reach.Visited.Count - 1, tree.Links.Count);
        Assert.Equal(reach.Unreachable.Order(), tree.Unreachable.Order());

        foreach (string id in reach.Visited.Where(id => id != "gateway"))
        {
            Assert.True(tree.CameFrom.ContainsKey(id), $"{id} was reachable but has no parent in the tree");
        }
    }

    [Fact]
    public void NoOtherSpanningTreeIsCheaper()
    {
        // Small enough to check every spanning tree by brute force, which is the only way
        // to show the result is the minimum rather than merely a connected one.
        MeshVertex[] radios =
        [
            Radio("gateway", 0, 0, gateway: true),
            Radio("a", 18, 4),
            Radio("b", 6, 17),
            Radio("c", 22, 20),
        ];

        MeshGraph graph = MeshGraph.Build(radios, rangeMetres: 40);
        MeshSpanningTree tree = graph.MinimumSpanningTree("gateway");

        double best = CheapestSpanningTreeByBruteForce(graph, radios.Length);

        Assert.Equal(radios.Length - 1, tree.Links.Count);
        Assert.Equal(best, tree.TotalPowerCost, 3);
    }

    [Fact]
    public void ARouteHomeFollowsTheTreeBackToTheGateway()
    {
        MeshGraph graph = RelayLine();
        MeshSpanningTree tree = graph.MinimumSpanningTree("gateway");

        MeshRoute route = graph.RouteToRoot("far", tree);

        Assert.True(route.IsReachable);
        Assert.Equal(2, route.Hops.Count);
        Assert.Equal(8d, route.TotalPowerCost, 3);

        // Nearest the node first: far to relay, then relay to gateway.
        Assert.True(route.Hops[0].Touches("far"));
        Assert.True(route.Hops[^1].Touches("gateway"));
    }

    [Fact]
    public void TheRouteFromTheGatewayToItselfIsEmptyButValid()
    {
        MeshGraph graph = RelayLine();
        MeshRoute route = graph.RouteToRoot("gateway", graph.MinimumSpanningTree("gateway"));

        Assert.True(route.IsReachable);
        Assert.Empty(route.Hops);
        Assert.Equal(0d, route.TotalPowerCost);
    }

    [Fact]
    public void ACutOffRadioHasNoRouteHome()
    {
        MeshGraph graph = MeshGraph.Build(
            [Radio("gateway", 0, 0, gateway: true), Radio("island", 500, 500)],
            rangeMetres: 30);

        MeshRoute route = graph.RouteToRoot("island", graph.MinimumSpanningTree("gateway"));

        Assert.False(route.IsReachable);
        Assert.Empty(route.Hops);
    }

    [Fact]
    public void BuildRejectsAnImpossibleRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MeshGraph.Build([Radio("a", 0, 0)], 0));
    }

    // Every subset of links of the right size, keeping the connected ones.
    private static double CheapestSpanningTreeByBruteForce(MeshGraph graph, int vertexCount)
    {
        MeshLink[] links = [.. graph.Links];
        double best = double.MaxValue;

        for (int mask = 0; mask < 1 << links.Length; mask++)
        {
            var chosen = new List<MeshLink>();

            for (int bit = 0; bit < links.Length; bit++)
            {
                if ((mask & (1 << bit)) != 0)
                {
                    chosen.Add(links[bit]);
                }
            }

            if (chosen.Count != vertexCount - 1 || !JoinsEveryone(chosen, vertexCount))
            {
                continue;
            }

            best = Math.Min(best, chosen.Sum(link => link.PowerCost));
        }

        return Math.Round(best, 3);
    }

    private static bool JoinsEveryone(List<MeshLink> links, int vertexCount)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();

        queue.Enqueue(links[0].FromId);
        seen.Add(links[0].FromId);

        while (queue.Count > 0)
        {
            string current = queue.Dequeue();

            foreach (MeshLink link in links.Where(link => link.Touches(current)))
            {
                if (seen.Add(link.OtherEnd(current)))
                {
                    queue.Enqueue(link.OtherEnd(current));
                }
            }
        }

        return seen.Count == vertexCount;
    }
}
