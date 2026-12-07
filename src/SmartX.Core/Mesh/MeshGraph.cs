namespace SmartX.Core.Mesh;

// The mesh as a graph: radios are vertices and the links they can hold are edges, stored as
// adjacency lists because each radio only hears a few neighbours. Built from a snapshot and
// never changed, so a walk always sees one consistent mesh.
public sealed class MeshGraph
{
    private readonly Dictionary<string, MeshVertex> _vertices;
    private readonly Dictionary<string, List<MeshLink>> _adjacency;

    private MeshGraph(
        Dictionary<string, MeshVertex> vertices,
        Dictionary<string, List<MeshLink>> adjacency,
        IReadOnlyList<MeshLink> links)
    {
        _vertices = vertices;
        _adjacency = adjacency;
        Links = links;
    }

    public IReadOnlyCollection<MeshVertex> Vertices => _vertices.Values;

    public IReadOnlyList<MeshLink> Links { get; }

    public int VertexCount => _vertices.Count;

    public int LinkCount => Links.Count;

    // Joins every pair of radios within rangeMetres. A link is stored once but reachable
    // from both ends, so the mesh is not charged twice for it.
    public static MeshGraph Build(IEnumerable<MeshVertex> vertices, double rangeMetres)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rangeMetres);

        var byId = new Dictionary<string, MeshVertex>(StringComparer.OrdinalIgnoreCase);

        foreach (MeshVertex vertex in vertices)
        {
            byId[vertex.Id] = vertex;
        }

        var adjacency = new Dictionary<string, List<MeshLink>>(byId.Count, StringComparer.OrdinalIgnoreCase);

        foreach (string id in byId.Keys)
        {
            adjacency[id] = [];
        }

        MeshVertex[] unique = [.. byId.Values];
        var links = new List<MeshLink>();

        for (int i = 0; i < unique.Length; i++)
        {
            for (int j = i + 1; j < unique.Length; j++)
            {
                if (unique[i].Position.DistanceTo(unique[j].Position) > rangeMetres)
                {
                    continue;
                }

                MeshLink link = MeshLink.Between(unique[i], unique[j]);
                links.Add(link);
                adjacency[link.FromId].Add(link);
                adjacency[link.ToId].Add(link);
            }
        }

        return new MeshGraph(byId, adjacency, links);
    }

    public bool Contains(string id) => _vertices.ContainsKey(id);

    public MeshVertex? Vertex(string id) => _vertices.GetValueOrDefault(id);

    public IReadOnlyList<MeshLink> LinksAt(string id) =>
        _adjacency.TryGetValue(id, out List<MeshLink>? links) ? links : [];

    // Breadth-first, so every node at one hop is reached before any at two and the first
    // time a node is seen is by its shortest path.
    public MeshReach BreadthFirstFrom(string startId, bool onlineOnly = true)
    {
        var visited = new List<string>();
        var hops = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var cameFrom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (CanStartAt(startId, onlineOnly))
        {
            var queue = new Queue<string>();
            queue.Enqueue(startId);
            hops[startId] = 0;

            while (queue.Count > 0)
            {
                string current = queue.Dequeue();
                visited.Add(current);

                foreach (MeshLink link in NeighbourLinks(current, onlineOnly))
                {
                    string next = link.OtherEnd(current);

                    if (hops.ContainsKey(next))
                    {
                        continue;
                    }

                    hops[next] = hops[current] + 1;
                    cameFrom[next] = current;
                    queue.Enqueue(next);
                }
            }
        }

        return new MeshReach(startId, visited, hops, cameFrom, Unreached(hops));
    }

    // Reaches the same radios as the breadth-first walk; only the order differs.
    public MeshReach DepthFirstFrom(string startId, bool onlineOnly = true)
    {
        var visited = new List<string>();
        var depth = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var cameFrom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (CanStartAt(startId, onlineOnly))
        {
            // An explicit stack, since a mesh can be a long chain of relays. Nodes are marked
            // when popped, not pushed, or the walk would stop being depth-first.
            var stack = new Stack<(string Id, string? Parent)>();
            stack.Push((startId, null));

            while (stack.Count > 0)
            {
                (string current, string? parent) = stack.Pop();

                if (depth.ContainsKey(current))
                {
                    continue;
                }

                depth[current] = parent is null ? 0 : depth[parent] + 1;

                if (parent is not null)
                {
                    cameFrom[current] = parent;
                }

                visited.Add(current);

                // Pushed in reverse so the cheapest neighbour comes off the stack first.
                foreach (MeshLink link in NeighbourLinks(current, onlineOnly).Reverse())
                {
                    string next = link.OtherEnd(current);

                    if (!depth.ContainsKey(next))
                    {
                        stack.Push((next, current));
                    }
                }
            }
        }

        return new MeshReach(startId, visited, depth, cameFrom, Unreached(depth));
    }

    // Prim's algorithm grown from the gateway, so the tree is rooted there and a node's route
    // home is its parent chain. The priority queue picks the cheapest crossing link each step.
    public MeshSpanningTree MinimumSpanningTree(string rootId, bool onlineOnly = true)
    {
        var chosen = new List<MeshLink>();
        var cameFrom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var settled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        double total = 0d;

        if (CanStartAt(rootId, onlineOnly))
        {
            var frontier = new PriorityQueue<MeshLink, double>();
            settled.Add(rootId);

            foreach (MeshLink link in NeighbourLinks(rootId, onlineOnly))
            {
                frontier.Enqueue(link, link.PowerCost);
            }

            while (frontier.TryDequeue(out MeshLink? link, out _))
            {
                // Both ends settled means this link would close a loop.
                if (settled.Contains(link.FromId) && settled.Contains(link.ToId))
                {
                    continue;
                }

                string added = settled.Contains(link.FromId) ? link.ToId : link.FromId;

                settled.Add(added);
                cameFrom[added] = link.OtherEnd(added);
                chosen.Add(link);
                total += link.PowerCost;

                foreach (MeshLink next in NeighbourLinks(added, onlineOnly))
                {
                    if (!settled.Contains(next.OtherEnd(added)))
                    {
                        frontier.Enqueue(next, next.PowerCost);
                    }
                }
            }
        }

        var reached = settled.ToDictionary(id => id, _ => 0, StringComparer.OrdinalIgnoreCase);

        return new MeshSpanningTree(rootId, chosen, cameFrom, Math.Round(total, 3), Unreached(reached));
    }

    // Follows the spanning tree from a node back to the root.
    public MeshRoute RouteToRoot(string fromId, MeshSpanningTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);

        var hops = new List<MeshLink>();
        var guard = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        double total = 0d;
        string current = fromId;

        while (!string.Equals(current, tree.RootId, StringComparison.OrdinalIgnoreCase))
        {
            if (!guard.Add(current) || !tree.CameFrom.TryGetValue(current, out string? parent))
            {
                return new MeshRoute(fromId, tree.RootId, [], 0d, IsReachable: false);
            }

            MeshLink? hop = LinksAt(current).FirstOrDefault(link => link.Touches(parent));

            if (hop is null)
            {
                return new MeshRoute(fromId, tree.RootId, [], 0d, IsReachable: false);
            }

            hops.Add(hop);
            total += hop.PowerCost;
            current = parent;
        }

        return new MeshRoute(fromId, tree.RootId, hops, Math.Round(total, 3), IsReachable: true);
    }

    private bool CanStartAt(string id, bool onlineOnly) =>
        _vertices.TryGetValue(id, out MeshVertex? vertex) && (!onlineOnly || vertex.IsOnline);

    // Cheapest link first, so ties resolve the same way on every run.
    private IEnumerable<MeshLink> NeighbourLinks(string id, bool onlineOnly)
    {
        IEnumerable<MeshLink> links = LinksAt(id).OrderBy(link => link.PowerCost);

        return onlineOnly
            ? links.Where(link => _vertices.TryGetValue(link.OtherEnd(id), out MeshVertex? other) && other.IsOnline)
            : links;
    }

    private List<string> Unreached(Dictionary<string, int> reached)
    {
        var missing = _vertices.Values
            .Where(vertex => !reached.ContainsKey(vertex.Id))
            .Select(vertex => vertex.Id)
            .ToList();

        missing.Sort(StringComparer.OrdinalIgnoreCase);
        return missing;
    }
}
