namespace SmartX.Core.Realtime;

// Values ascend with patience, not severity, because PriorityQueue dequeues the smallest
// priority first.
public enum StreamPriority
{
    Critical = 0,
    Elevated = 1,
    Normal = 2,
}

public readonly record struct QueuedItem<T>(T Item, StreamPriority Priority, DateTimeOffset EnqueuedUtc);

// The telemetry intake: a FIFO Queue<T> for routine packets and a PriorityQueue that is always
// drained first, so urgent packets overtake them. The routine queue is bounded and sheds its
// oldest packet when full; urgent packets are never dropped.
public sealed class StreamIntake<T>
{
    private readonly Queue<QueuedItem<T>> _telemetryQueue;
    private readonly PriorityQueue<QueuedItem<T>, StreamPriority> _criticalAlertQueue = new();
    private readonly Lock _gate = new();
    private readonly int _capacity;

    private long _enqueued;
    private long _processed;
    private long _urgentProcessed;
    private long _bypassed;
    private long _dropped;
    private int _peakDepth;
    private double _totalWaitMs;
    private double _totalUrgentWaitMs;

    public StreamIntake(int capacity = 8192)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);

        _capacity = capacity;
        _telemetryQueue = new Queue<QueuedItem<T>>(Math.Min(capacity, 1024));
    }

    public int StandardDepth
    {
        get { lock (_gate) { return _telemetryQueue.Count; } }
    }

    // Normally zero, because urgent items are taken first.
    public int UrgentDepth
    {
        get { lock (_gate) { return _criticalAlertQueue.Count; } }
    }

    public int Capacity => _capacity;

    // Returns false if an older routine item had to be dropped to make room.
    public bool Enqueue(T item, StreamPriority priority, DateTimeOffset nowUtc)
    {
        var queued = new QueuedItem<T>(item, priority, nowUtc);
        bool accepted = true;

        lock (_gate)
        {
            _enqueued++;

            if (priority == StreamPriority.Normal)
            {
                if (_telemetryQueue.Count >= _capacity)
                {
                    // Shedding the oldest keeps the freshest view of the fleet, which is
                    // what the operator is looking at.
                    _telemetryQueue.Dequeue();
                    _dropped++;
                    accepted = false;
                }

                _telemetryQueue.Enqueue(queued);
                _peakDepth = Math.Max(_peakDepth, _telemetryQueue.Count);
            }
            else
            {
                _criticalAlertQueue.Enqueue(queued, priority);
            }
        }

        return accepted;
    }

    // The most urgent item if any is waiting, otherwise whatever has waited longest.
    public bool TryDequeue(DateTimeOffset nowUtc, out QueuedItem<T> item)
    {
        lock (_gate)
        {
            if (_criticalAlertQueue.TryDequeue(out QueuedItem<T> urgent, out _))
            {
                // Only counted when something routine was actually overtaken, so the figure
                // on the dashboard means what it says.
                if (_telemetryQueue.Count > 0)
                {
                    _bypassed++;
                }

                _urgentProcessed++;
                _totalUrgentWaitMs += (nowUtc - urgent.EnqueuedUtc).TotalMilliseconds;
                _processed++;
                item = urgent;
                return true;
            }

            if (_telemetryQueue.TryDequeue(out QueuedItem<T> standard))
            {
                _processed++;
                _totalWaitMs += (nowUtc - standard.EnqueuedUtc).TotalMilliseconds;
                item = standard;
                return true;
            }
        }

        item = default;
        return false;
    }

    public StreamIntakeMetrics Snapshot()
    {
        lock (_gate)
        {
            long routineProcessed = _processed - _urgentProcessed;

            return new StreamIntakeMetrics(
                StandardDepth: _telemetryQueue.Count,
                UrgentDepth: _criticalAlertQueue.Count,
                Capacity: _capacity,
                PeakStandardDepth: _peakDepth,
                TotalEnqueued: _enqueued,
                TotalProcessed: _processed,
                UrgentProcessed: _urgentProcessed,
                BypassCount: _bypassed,
                DroppedCount: _dropped,
                AverageWaitMs: routineProcessed == 0 ? 0d : Math.Round(_totalWaitMs / routineProcessed, 2),
                AverageUrgentWaitMs: _urgentProcessed == 0 ? 0d : Math.Round(_totalUrgentWaitMs / _urgentProcessed, 2));
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _telemetryQueue.Clear();
            _criticalAlertQueue.Clear();
        }
    }
}

// BypassCount is the figure that shows the priority queue earning its place: urgent items
// that overtook at least one waiting routine item.
public sealed record StreamIntakeMetrics(
    int StandardDepth,
    int UrgentDepth,
    int Capacity,
    int PeakStandardDepth,
    long TotalEnqueued,
    long TotalProcessed,
    long UrgentProcessed,
    long BypassCount,
    long DroppedCount,
    double AverageWaitMs,
    double AverageUrgentWaitMs);
