using SmartX.Core.Analytics;
using SmartX.Core.Collections;
using SmartX.Core.Contracts;
using SmartX.Core.Telemetry;

namespace SmartX.Client.Services;

// One node as the dashboard holds it. Updates only carry what changed, so the recent readings
// are kept here in the same RingBuffer the gateway uses.
public sealed class NodeView
{
    private readonly RingBuffer<double> _window;

    private NodeView(NodeSnapshot snapshot, int windowSize)
    {
        MacAddress = snapshot.MacAddress;
        NodeLabel = snapshot.NodeLabel;
        Placement = snapshot.Placement;
        Zone = snapshot.Zone;
        Category = snapshot.Category;
        Unit = snapshot.Unit;

        _window = new RingBuffer<double>(windowSize);

        foreach (double value in snapshot.Window)
        {
            _window.Add(value);
        }

        Apply(snapshot.Health, snapshot.LastValue, snapshot.ZScore, snapshot.Mean,
            snapshot.StandardDeviation, snapshot.SampleCount, snapshot.LastSeenUtc);
    }

    public string MacAddress { get; }

    public string NodeLabel { get; }

    public string Placement { get; }

    public string Zone { get; }

    public SensorCategory Category { get; }

    public string Unit { get; }

    public NodeHealth Health { get; private set; }

    public double LastValue { get; private set; }

    public double ZScore { get; private set; }

    public double Mean { get; private set; }

    public double StandardDeviation { get; private set; }

    public long SampleCount { get; private set; }

    public DateTimeOffset? LastSeenUtc { get; private set; }

    public IReadOnlyList<double> Window => _window;

    public static NodeView From(NodeSnapshot snapshot, int windowSize = 60) => new(snapshot, windowSize);

    // Applies a pushed update and extends the local reading history.
    public void Apply(NodeUpdate update)
    {
        // A node marked offline stopped reporting, so there is no new reading to add.
        if (update.Health != NodeHealth.Disconnected)
        {
            _window.Add(update.LastValue);
        }

        Apply(update.Health, update.LastValue, update.ZScore, update.Mean,
            update.StandardDeviation, update.SampleCount, update.LastSeenUtc);
    }

    private void Apply(
        NodeHealth health,
        double lastValue,
        double zScore,
        double mean,
        double standardDeviation,
        long sampleCount,
        DateTimeOffset? lastSeenUtc)
    {
        Health = health;
        LastValue = lastValue;
        ZScore = zScore;
        Mean = mean;
        StandardDeviation = standardDeviation;
        SampleCount = sampleCount;
        LastSeenUtc = lastSeenUtc;
    }
}
