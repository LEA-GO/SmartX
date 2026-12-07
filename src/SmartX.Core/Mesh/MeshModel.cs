namespace SmartX.Core.Mesh;

// A position on the site plan, in metres from the gateway.
public readonly record struct MeshPoint(double X, double Y)
{
    public double DistanceTo(MeshPoint other)
    {
        double dx = X - other.X;
        double dy = Y - other.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }
}

// One radio in the mesh: a sensor node, or the gateway.
public sealed record MeshVertex(
    string Id,
    string Label,
    string Zone,
    MeshPoint Position,
    bool IsGateway,
    bool IsOnline);

// A link between two radios in range of each other. Its cost is transmit power, which grows
// with the square of the distance: two 20 m hops cost 8 against one 40 m hop's 16.
public sealed record MeshLink(string FromId, string ToId, double Metres, double PowerCost)
{
    // A hop this long costs one unit, which keeps the numbers readable on screen.
    public const double ReferenceMetres = 10d;

    public static MeshLink Between(MeshVertex from, MeshVertex to)
    {
        double metres = from.Position.DistanceTo(to.Position);
        double hops = metres / ReferenceMetres;

        return new MeshLink(from.Id, to.Id, Math.Round(metres, 2), Math.Round(hops * hops, 3));
    }

    // Ignoring case, the same way the graph's dictionaries compare ids.
    public string OtherEnd(string id) =>
        string.Equals(id, FromId, StringComparison.OrdinalIgnoreCase) ? ToId : FromId;

    public bool Touches(string id) =>
        string.Equals(id, FromId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(id, ToId, StringComparison.OrdinalIgnoreCase);
}

// What a traversal found. Unreachable covers both the radios that are off the air and the
// live ones whose only path ran through them.
public sealed record MeshReach(
    string StartId,
    IReadOnlyList<string> Visited,
    IReadOnlyDictionary<string, int> Hops,
    IReadOnlyDictionary<string, string> CameFrom,
    IReadOnlyList<string> Unreachable)
{
    public bool CanReach(string id) => Hops.ContainsKey(id);
}

// The cheapest set of links that still joins every reachable radio to the gateway.
public sealed record MeshSpanningTree(
    string RootId,
    IReadOnlyList<MeshLink> Links,
    IReadOnlyDictionary<string, string> CameFrom,
    double TotalPowerCost,
    IReadOnlyList<string> Unreachable);

// The hops one node's telemetry takes to the gateway, nearest the node first.
public sealed record MeshRoute(
    string FromId,
    string ToId,
    IReadOnlyList<MeshLink> Hops,
    double TotalPowerCost,
    bool IsReachable);
