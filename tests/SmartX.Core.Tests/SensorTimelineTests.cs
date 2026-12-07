using SmartX.Core.Analytics;
using SmartX.Core.History;

namespace SmartX.Core.Tests;

// Covers the timestamp-ordered log behind the timeline graph: readings go in as they arrive and
// come out in time order, without the log ever being sorted on read.
public sealed class SensorTimelineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 14, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NewHistory_IsEmpty()
    {
        var history = new SensorTimeline();

        Assert.Equal(0, history.Count);
        Assert.Null(history.Oldest);
        Assert.Null(history.Newest);
        Assert.Empty(history.Range(T0, T0.AddHours(1)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Constructor_RejectsNonPositiveWindow(int window) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new SensorTimeline(window));

    // Readings do not always arrive in order, and the log has to be ordered anyway: that is the
    // reason for a sorted structure rather than an append-only list.
    [Fact]
    public void ReadingsAddedOutOfOrder_AreStoredInTimeOrder()
    {
        var history = new SensorTimeline();

        history.Add(T0.AddSeconds(30), 3d, NodeHealth.Healthy);
        history.Add(T0, 1d, NodeHealth.Healthy);
        history.Add(T0.AddSeconds(15), 2d, NodeHealth.Healthy);

        Assert.Equal([1d, 2d, 3d], history.Range(T0, T0.AddMinutes(1)).Select(p => p.Value));
        Assert.Equal(T0, history.Oldest);
        Assert.Equal(T0.AddSeconds(30), history.Newest);
    }

    // A node that batches readings can stamp two of them identically, and a dictionary cannot
    // hold one key twice. Neither reading may be lost.
    [Fact]
    public void ReadingsSharingATimestamp_AreBothKept()
    {
        var history = new SensorTimeline();

        history.Add(T0, 10d, NodeHealth.Healthy);
        history.Add(T0, 11d, NodeHealth.Healthy);
        history.Add(T0, 12d, NodeHealth.Healthy);

        Assert.Equal(3, history.Count);
        Assert.Equal([10d, 11d, 12d], history.Range(T0, T0.AddSeconds(1)).Select(p => p.Value));
    }

    [Fact]
    public void WindowFull_DropsTheOldestReading()
    {
        var history = new SensorTimeline(window: 3);

        for (int i = 0; i < 6; i++)
        {
            history.Add(T0.AddSeconds(i), i, NodeHealth.Healthy);
        }

        Assert.Equal(3, history.Count);
        Assert.Equal([3d, 4d, 5d], history.Latest(3).Select(p => p.Value));
        Assert.Equal(T0.AddSeconds(3), history.Oldest);
    }

    [Fact]
    public void Range_ReturnsOnlyReadingsInsideTheBounds()
    {
        var history = new SensorTimeline();

        for (int i = 0; i < 10; i++)
        {
            history.Add(T0.AddMinutes(i), i, NodeHealth.Healthy);
        }

        IReadOnlyList<TelemetryPoint> window = history.Range(T0.AddMinutes(3), T0.AddMinutes(5));

        Assert.Equal([3d, 4d, 5d], window.Select(p => p.Value));
    }

    [Fact]
    public void Range_WithTheBoundsTheWrongWayRound_IsEmpty()
    {
        var history = new SensorTimeline();
        history.Add(T0, 1d, NodeHealth.Healthy);

        Assert.Empty(history.Range(T0.AddMinutes(5), T0));
    }

    // A chart a few hundred pixels wide cannot show thousands of points, so a long range is
    // thinned before it is sent rather than after it arrives.
    [Fact]
    public void Range_ThinsLongWindowsToTheRequestedSize()
    {
        var history = new SensorTimeline();

        for (int i = 0; i < 1_000; i++)
        {
            history.Add(T0.AddSeconds(i), i, NodeHealth.Healthy);
        }

        IReadOnlyList<TelemetryPoint> thinned = history.Range(T0, T0.AddSeconds(1_000), maxPoints: 100);

        Assert.InRange(thinned.Count, 50, 101);

        // The newest reading is the one an operator looks at first, so thinning never drops it.
        Assert.Equal(999d, thinned[^1].Value);
    }

    [Fact]
    public void Range_ShorterThanTheLimit_IsReturnedWhole()
    {
        var history = new SensorTimeline();

        for (int i = 0; i < 10; i++)
        {
            history.Add(T0.AddSeconds(i), i, NodeHealth.Healthy);
        }

        Assert.Equal(10, history.Range(T0, T0.AddMinutes(1), maxPoints: 500).Count);
    }

    [Fact]
    public void Latest_ReturnsTheMostRecentReadingsOldestFirst()
    {
        var history = new SensorTimeline();

        for (int i = 0; i < 10; i++)
        {
            history.Add(T0.AddSeconds(i), i, NodeHealth.Healthy);
        }

        Assert.Equal([7d, 8d, 9d], history.Latest(3).Select(p => p.Value));
    }

    [Fact]
    public void Latest_AsksForMoreThanIsStored_ReturnsEverything()
    {
        var history = new SensorTimeline();
        history.Add(T0, 1d, NodeHealth.Healthy);

        Assert.Single(history.Latest(50));
    }

    [Fact]
    public void StoredPointsKeepTheirHealthState()
    {
        var history = new SensorTimeline();
        history.Add(T0, 41.5d, NodeHealth.Anomalous);

        Assert.Equal(NodeHealth.Anomalous, history.Latest(1)[0].Health);
    }

    [Fact]
    public void Clear_EmptiesTheLog()
    {
        var history = new SensorTimeline();
        history.Add(T0, 1d, NodeHealth.Healthy);

        history.Clear();

        Assert.Equal(0, history.Count);
    }
}
