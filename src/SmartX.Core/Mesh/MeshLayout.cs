namespace SmartX.Core.Mesh;

// Works out where each radio sits, since nodes register with a zone but no coordinates. Zones
// form a chain away from the gateway, and a node's offset in its zone comes from a hash of its
// MAC, so it keeps its place as the fleet grows.
public sealed class MeshLayout
{
    public const string GatewayId = "gateway";

    public static readonly MeshPoint GatewayPosition = new(0d, 0d);

    public const double DefaultRangeMetres = 38d;
    public const double FirstZoneMetres = 22d;
    public const double ZoneStepMetres = 26d;
    public const double ZoneSpreadMetres = 5d;

    // How far the chain turns at each zone. Enough to curve the site into an arc, little
    // enough that zones two apart stay out of range of each other.
    private const double TurnDegrees = 30d;

    private readonly Dictionary<string, int> _zoneIndex;

    private MeshLayout(Dictionary<string, int> zoneIndex) => _zoneIndex = zoneIndex;

    public static MeshLayout For(IEnumerable<string> zones)
    {
        ArgumentNullException.ThrowIfNull(zones);

        var ordered = zones
            .Where(zone => !string.IsNullOrWhiteSpace(zone))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(zone => zone, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var index = new Dictionary<string, int>(ordered.Count, StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < ordered.Count; i++)
        {
            index[ordered[i]] = i;
        }

        return new MeshLayout(index);
    }

    public MeshPoint ZoneCentre(string zone)
    {
        int position = _zoneIndex.TryGetValue(zone ?? string.Empty, out int found) ? found : 0;

        double x = FirstZoneMetres;
        double y = 0d;

        for (int step = 1; step <= position; step++)
        {
            double bearing = TurnDegrees * step * Math.PI / 180d;
            x += ZoneStepMetres * Math.Cos(bearing);
            y += ZoneStepMetres * Math.Sin(bearing);
        }

        return new MeshPoint(Math.Round(x, 2), Math.Round(y, 2));
    }

    public MeshPoint PositionOf(string zone, string nodeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);

        MeshPoint centre = ZoneCentre(zone);
        uint hash = StableHash(nodeId);

        // Low bits give the bearing, the next ones the distance out. The square root keeps
        // nodes spread evenly over the disc instead of bunched in the middle.
        double angle = 2d * Math.PI * (hash % 1024) / 1024d;
        double spread = ZoneSpreadMetres * Math.Sqrt(((hash >> 10) % 1024) / 1024d);

        return new MeshPoint(
            Math.Round(centre.X + (spread * Math.Cos(angle)), 2),
            Math.Round(centre.Y + (spread * Math.Sin(angle)), 2));
    }

    // FNV-1a. String.GetHashCode is seeded per process, so nodes would move every restart.
    private static uint StableHash(string value)
    {
        const uint offsetBasis = 2166136261u;
        const uint prime = 16777619u;

        uint hash = offsetBasis;

        foreach (char c in value)
        {
            hash ^= char.ToUpperInvariant(c);
            hash *= prime;
        }

        return hash;
    }
}
