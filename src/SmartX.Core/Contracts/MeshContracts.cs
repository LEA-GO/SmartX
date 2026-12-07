namespace SmartX.Core.Contracts;

// One radio as the console draws it. Position is in metres from the gateway at the origin,
// so the client only has to scale the plan to its canvas.
public sealed record MeshNodeDto(
    string MacAddress,
    string Label,
    string Zone,
    double X,
    double Y,
    bool IsGateway,
    bool IsOnline,
    bool IsReachable,
    int Hops);

// InSpanningTree marks the links telemetry actually routes over, so the console can draw
// those solid and the rest faintly.
public sealed record MeshLinkDto(
    string FromId,
    string ToId,
    double Metres,
    double PowerCost,
    bool InSpanningTree);

// StarPowerCost is what the fleet would cost if every node transmitted straight to the
// gateway instead of relaying, which is what makes the spanning tree's saving a number.
public sealed record MeshViewDto(
    IReadOnlyList<MeshNodeDto> Nodes,
    IReadOnlyList<MeshLinkDto> Links,
    double RangeMetres,
    int OnlineCount,
    int ReachableCount,
    IReadOnlyList<string> UnreachableIds,
    double SpanningTreePowerCost,
    double StarPowerCost,
    DateTimeOffset GeneratedUtc)
{
    public double PowerSavedPercent => StarPowerCost <= 0d
        ? 0d
        : Math.Round((StarPowerCost - SpanningTreePowerCost) * 100d / StarPowerCost, 1);
}

public sealed record MeshHopDto(
    string FromId,
    string FromLabel,
    string ToId,
    string ToLabel,
    double Metres,
    double PowerCost);

// The path one node's telemetry takes home, nearest the node first.
public sealed record MeshRouteDto(
    string MacAddress,
    string Label,
    bool IsReachable,
    int HopCount,
    double TotalPowerCost,
    double DirectPowerCost,
    IReadOnlyList<MeshHopDto> Hops);

// Visited is in the order the walk reached each radio. Depth is how many hops from the
// gateway the walk was when it got there: the fewest hops for breadth-first, the depth of
// the branch it was following for depth-first.
public sealed record MeshReachDto(
    string StartId,
    string Strategy,
    IReadOnlyList<string> Visited,
    IReadOnlyList<string> Unreachable,
    IReadOnlyList<string> OfflineIds,
    IReadOnlyDictionary<string, int> Depth);
