namespace SmartX.Core.Analytics;

public enum NodeHealth
{
    // Not enough samples yet to judge.
    WarmingUp = 0,
    Healthy = 1,
    Elevated = 2,
    Anomalous = 3,
    Disconnected = 4,
}

// Tracks one node's state from its own baseline and the time since its last packet. Entering
// an alert takes 3 sigma and leaving it 1.5, and it needs several breaches in a row, so one
// noisy reading cannot make the state flicker.
public sealed class NodeHealthMonitor
{
    public const double EnterThreshold = 3.0d;
    public const double ExitThreshold = 1.5d;
    public const int ConsecutiveBreachesToAlarm = 3;
    public const int ConsecutiveClearsToRecover = 3;

    private readonly WelfordAccumulator _baseline = new();
    private readonly TimeSpan _disconnectAfter;
    private readonly bool _scoreDeviations;

    private int _consecutiveBreaches;
    private int _consecutiveClears;

    // scoreDeviations must be false for actuators. A valve reports on or off, so its baseline
    // sits near zero with almost no spread and the first legitimate opening scores several
    // sigma out. Those nodes are watched for liveness only.
    public NodeHealthMonitor(TimeSpan disconnectAfter, bool scoreDeviations = true)
    {
        _disconnectAfter = disconnectAfter > TimeSpan.Zero ? disconnectAfter : TimeSpan.FromSeconds(10);
        _scoreDeviations = scoreDeviations;
    }

    public WelfordAccumulator Baseline => _baseline;

    public NodeHealth Health { get; private set; } = NodeHealth.WarmingUp;

    public double LastZScore { get; private set; }

    public double LastValue { get; private set; }

    public DateTimeOffset? LastSeenUtc { get; private set; }

    // Returns true if this reading changed the node's state. The alert list only records
    // changes, so it never fills up with one entry per packet.
    public bool Observe(double value, DateTimeOffset observedUtc)
    {
        NodeHealth previous = Health;

        LastValue = value;
        LastSeenUtc = observedUtc;

        // Scored against the baseline as it stood before this reading, so a large value
        // is measured against normal rather than partly against itself.
        double z = _baseline.ZScore(value);
        LastZScore = _scoreDeviations ? z : 0d;
        _baseline.Add(value);

        if (!_baseline.IsWarm)
        {
            Health = NodeHealth.WarmingUp;
            return Health != previous;
        }

        if (!_scoreDeviations)
        {
            Health = NodeHealth.Healthy;
            return Health != previous;
        }

        double magnitude = Math.Abs(z);

        if (magnitude >= EnterThreshold)
        {
            _consecutiveClears = 0;
            _consecutiveBreaches++;

            Health = _consecutiveBreaches >= ConsecutiveBreachesToAlarm
                ? NodeHealth.Anomalous
                : NodeHealth.Elevated;
        }
        else if (magnitude <= ExitThreshold)
        {
            _consecutiveBreaches = 0;
            _consecutiveClears++;

            if (Health is not NodeHealth.Anomalous || _consecutiveClears >= ConsecutiveClearsToRecover)
            {
                Health = NodeHealth.Healthy;
            }
        }
        else
        {
            // Between the two thresholds: neither a breach nor a clear, so the state is
            // left as it was.
            _consecutiveBreaches = 0;
            _consecutiveClears = 0;

            if (Health == NodeHealth.WarmingUp)
            {
                Health = NodeHealth.Healthy;
            }
        }

        return Health != previous;
    }

    // Marks a node disconnected once it has gone quiet. A dropout produces no packet, so
    // nothing on the ingestion path can notice it. Returns true if the state changed.
    public bool Sweep(DateTimeOffset nowUtc)
    {
        if (LastSeenUtc is not { } lastSeen)
        {
            return false;
        }

        NodeHealth previous = Health;

        if (nowUtc - lastSeen > _disconnectAfter)
        {
            Health = NodeHealth.Disconnected;
        }
        else if (Health == NodeHealth.Disconnected)
        {
            // Back on the air. The baseline is kept, otherwise every brief dropout would
            // blind the detector for another warm-up period.
            _consecutiveBreaches = 0;
            _consecutiveClears = 0;
            Health = _baseline.IsWarm ? NodeHealth.Healthy : NodeHealth.WarmingUp;
        }

        return Health != previous;
    }
}
