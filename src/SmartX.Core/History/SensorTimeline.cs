using SmartX.Core.Analytics;
using SmartX.Core.Collections;

namespace SmartX.Core.History;

public readonly record struct TelemetryPoint(DateTimeOffset TimestampUtc, double Value, NodeHealth Health);

// One node's readings in timestamp order, kept in an AvlTree so a range query can start at the
// lower bound instead of scanning from the first reading.
public sealed class SensorTimeline
{
    // Fifteen minutes at four readings a second, so the longest view on the dashboard can
    // actually fill.
    public const int DefaultWindow = 3_600;

    private readonly AvlTree<DateTimeOffset, TelemetryPoint> _points = new();
    private readonly Lock _gate = new();
    private readonly int _window;

    public SensorTimeline(int window = DefaultWindow)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(window);
        _window = window;
    }

    public int Count
    {
        get { lock (_gate) { return _points.Count; } }
    }

    public int Window => _window;

    // Timestamps climb, which is the order that collapses an unbalanced tree into a list,
    // so this staying near log2(Count) shows the rebalancing is working.
    public int Depth
    {
        get { lock (_gate) { return _points.Height; } }
    }

    public void Add(DateTimeOffset timestampUtc, double value, NodeHealth health)
    {
        lock (_gate)
        {
            DateTimeOffset stamp = timestampUtc;

            // Two readings can share a timestamp when a node batches them, and the key has
            // to be unique, so the later one is nudged on by a tick.
            while (!_points.TryAdd(stamp, new TelemetryPoint(stamp, value, health)))
            {
                stamp = stamp.AddTicks(1);
            }

            while (_points.Count > _window && _points.TryMin(out DateTimeOffset oldest, out _))
            {
                _points.Remove(oldest);
            }
        }
    }

    // maxPoints thins the result by taking every nth point: a chart 600 pixels wide cannot
    // show thousands of them, so sending them all only slows the browser down.
    public IReadOnlyList<TelemetryPoint> Range(DateTimeOffset fromUtc, DateTimeOffset toUtc, int maxPoints = 0)
    {
        if (toUtc < fromUtc)
        {
            return [];
        }

        List<TelemetryPoint> window;

        lock (_gate)
        {
            IReadOnlyList<KeyValuePair<DateTimeOffset, TelemetryPoint>> matches = _points.Range(fromUtc, toUtc);
            window = new List<TelemetryPoint>(matches.Count);

            foreach (KeyValuePair<DateTimeOffset, TelemetryPoint> entry in matches)
            {
                window.Add(entry.Value);
            }
        }

        if (maxPoints <= 0 || window.Count <= maxPoints)
        {
            return window;
        }

        int stride = (int)Math.Ceiling(window.Count / (double)maxPoints);
        var reduced = new List<TelemetryPoint>((window.Count / stride) + 1);

        for (int i = 0; i < window.Count; i += stride)
        {
            reduced.Add(window[i]);
        }

        // The latest reading is what an operator looks at first, so thinning never drops it.
        if (reduced[^1].TimestampUtc != window[^1].TimestampUtc)
        {
            reduced.Add(window[^1]);
        }

        return reduced;
    }

    // The most recent readings, oldest first.
    public IReadOnlyList<TelemetryPoint> Latest(int take)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);

        lock (_gate)
        {
            IReadOnlyList<KeyValuePair<DateTimeOffset, TelemetryPoint>> newest = _points.Last(take);
            var points = new List<TelemetryPoint>(newest.Count);

            foreach (KeyValuePair<DateTimeOffset, TelemetryPoint> entry in newest)
            {
                points.Add(entry.Value);
            }

            return points;
        }
    }

    public DateTimeOffset? Oldest
    {
        get
        {
            lock (_gate)
            {
                return _points.TryMin(out DateTimeOffset oldest, out _) ? oldest : null;
            }
        }
    }

    public DateTimeOffset? Newest
    {
        get
        {
            lock (_gate)
            {
                return _points.TryMax(out DateTimeOffset newest, out _) ? newest : null;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _points.Clear();
        }
    }
}
