namespace SmartX.Core.Faults;

public enum FaultKind
{
    Disconnected = 0,
    OutOfRange = 1,
    Critical = 2,
}

// Equality covers the node and the kind of fault only - not the message or the time. That
// is what makes the set deduplicate: the twentieth "node is offline" for the same node is
// equal to the first, so HashSet.Add rejects it and the original keeps its start time.
public sealed class FaultEntry : IEquatable<FaultEntry>
{
    public FaultEntry(string macAddress, FaultKind kind, string message, DateTimeOffset raisedUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(macAddress);

        MacAddress = macAddress;
        Kind = kind;
        Message = message;
        RaisedUtc = raisedUtc;
    }

    public string MacAddress { get; }

    public FaultKind Kind { get; }

    public string Message { get; }

    public DateTimeOffset RaisedUtc { get; }

    // A key-only entry, for looking a fault up or clearing it.
    public static FaultEntry Key(string macAddress, FaultKind kind) =>
        new(macAddress, kind, string.Empty, DateTimeOffset.MinValue);

    public bool Equals(FaultEntry? other) =>
        other is not null
        && Kind == other.Kind
        && string.Equals(MacAddress, other.MacAddress, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => Equals(obj as FaultEntry);

    public override int GetHashCode() => HashCode.Combine(MacAddress.ToUpperInvariant(), Kind);

    public override string ToString() => $"{Kind} on {MacAddress}";
}

// The faults standing against the fleet. A set, so a fault reported on every sweep or packet
// is stored once and its repeats are only counted.
public sealed class ActiveFaultSet
{
    private readonly HashSet<FaultEntry> _active = [];
    private readonly Lock _gate = new();

    private long _raised;
    private long _suppressed;
    private long _cleared;

    public int Count
    {
        get { lock (_gate) { return _active.Count; } }
    }

    public long SuppressedDuplicates
    {
        get { lock (_gate) { return _suppressed; } }
    }

    public long TotalRaised
    {
        get { lock (_gate) { return _raised; } }
    }

    public long TotalCleared
    {
        get { lock (_gate) { return _cleared; } }
    }

    // True when the fault is new and an alert should go out; false when it is a repeat.
    public bool TryRaise(FaultEntry fault)
    {
        ArgumentNullException.ThrowIfNull(fault);

        lock (_gate)
        {
            if (_active.Add(fault))
            {
                _raised++;
                return true;
            }

            _suppressed++;
            return false;
        }
    }

    public bool Clear(string macAddress, FaultKind kind)
    {
        lock (_gate)
        {
            if (_active.Remove(FaultEntry.Key(macAddress, kind)))
            {
                _cleared++;
                return true;
            }

            return false;
        }
    }

    public bool IsActive(string macAddress, FaultKind kind)
    {
        lock (_gate)
        {
            return _active.Contains(FaultEntry.Key(macAddress, kind));
        }
    }

    // Gets the stored entry back, with the time the fault actually started.
    public bool TryGet(string macAddress, FaultKind kind, out FaultEntry fault)
    {
        lock (_gate)
        {
            return _active.TryGetValue(FaultEntry.Key(macAddress, kind), out fault!);
        }
    }

    public IReadOnlyList<FaultEntry> Snapshot()
    {
        lock (_gate)
        {
            return [.. _active.OrderBy(f => f.RaisedUtc)];
        }
    }

    public IReadOnlyList<string> DisconnectedNodes()
    {
        lock (_gate)
        {
            return [.. _active.Where(f => f.Kind == FaultKind.Disconnected).Select(f => f.MacAddress)];
        }
    }

    // Set arithmetic does the comparison: whatever is in the set but no longer silent has
    // recovered, and whatever is silent but not in the set is new. Doing this by hand means
    // a nested walk over both collections.
    public IReadOnlyList<string> ReconcileDisconnected(
        IEnumerable<string> silentNodes,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(silentNodes);

        var silent = new HashSet<string>(silentNodes, StringComparer.OrdinalIgnoreCase);
        var recovered = new List<string>();

        lock (_gate)
        {
            foreach (FaultEntry fault in _active.Where(f => f.Kind == FaultKind.Disconnected).ToList())
            {
                if (!silent.Contains(fault.MacAddress))
                {
                    _active.Remove(fault);
                    _cleared++;
                    recovered.Add(fault.MacAddress);
                }
            }

            foreach (string mac in silent)
            {
                if (_active.Add(new FaultEntry(mac, FaultKind.Disconnected, "No telemetry received.", nowUtc)))
                {
                    _raised++;
                }
                else
                {
                    _suppressed++;
                }
            }
        }

        return recovered;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _active.Clear();
        }
    }
}
