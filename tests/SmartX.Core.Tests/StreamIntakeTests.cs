using SmartX.Core.Realtime;

namespace SmartX.Core.Tests;

// Covers the intake the API hands every arriving packet to: a FIFO queue for routine traffic
// and a priority queue that lets a fault overtake it.
public sealed class StreamIntakeTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 14, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NewIntake_IsEmpty()
    {
        var intake = new StreamIntake<string>();

        Assert.Equal(0, intake.StandardDepth);
        Assert.Equal(0, intake.UrgentDepth);
        Assert.False(intake.TryDequeue(T0, out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_RejectsNonPositiveCapacity(int capacity) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new StreamIntake<string>(capacity));

    // Routine packets keep the order they arrived in; that is the whole point of the queue.
    [Fact]
    public void RoutinePackets_LeaveInArrivalOrder()
    {
        var intake = new StreamIntake<string>();

        foreach (string packet in new[] { "first", "second", "third" })
        {
            intake.Enqueue(packet, StreamPriority.Normal, T0);
        }

        Assert.Equal(["first", "second", "third"], Drain(intake));
    }

    // The behaviour the specification asks for: a critical reading must not wait behind the routine
    // traffic that arrived before it.
    [Fact]
    public void UrgentPacket_OvertakesRoutineTrafficAlreadyWaiting()
    {
        var intake = new StreamIntake<string>();

        for (int i = 0; i < 500; i++)
        {
            intake.Enqueue($"routine-{i}", StreamPriority.Normal, T0);
        }

        intake.Enqueue("critical", StreamPriority.Critical, T0);

        Assert.True(intake.TryDequeue(T0, out QueuedItem<string> first));
        Assert.Equal("critical", first.Item);
    }

    [Fact]
    public void CriticalPacket_IsTakenBeforeAnElevatedOne()
    {
        var intake = new StreamIntake<string>();

        intake.Enqueue("elevated", StreamPriority.Elevated, T0);
        intake.Enqueue("critical", StreamPriority.Critical, T0);

        Assert.Equal(["critical", "elevated"], Drain(intake));
    }

    // A bypass is only counted when something was actually overtaken.
    [Fact]
    public void BypassCount_IgnoresUrgentPacketsThatOvertookNothing()
    {
        var intake = new StreamIntake<string>();

        intake.Enqueue("critical", StreamPriority.Critical, T0);
        intake.TryDequeue(T0, out _);

        Assert.Equal(0, intake.Snapshot().BypassCount);

        intake.Enqueue("routine", StreamPriority.Normal, T0);
        intake.Enqueue("critical", StreamPriority.Critical, T0);
        intake.TryDequeue(T0, out _);

        Assert.Equal(1, intake.Snapshot().BypassCount);
    }

    // A gateway that falls behind must shed load rather than grow its backlog until the process
    // dies, and the newest readings are the ones worth keeping.
    [Fact]
    public void FullIntake_DropsTheOldestRoutinePacket()
    {
        var intake = new StreamIntake<string>(capacity: 3);

        Assert.True(intake.Enqueue("a", StreamPriority.Normal, T0));
        Assert.True(intake.Enqueue("b", StreamPriority.Normal, T0));
        Assert.True(intake.Enqueue("c", StreamPriority.Normal, T0));
        Assert.False(intake.Enqueue("d", StreamPriority.Normal, T0));

        Assert.Equal(["b", "c", "d"], Drain(intake));
        Assert.Equal(1, intake.Snapshot().DroppedCount);
    }

    // Capacity applies to routine traffic only: a fault is never dropped.
    [Fact]
    public void UrgentPackets_AreNeverDropped()
    {
        var intake = new StreamIntake<string>(capacity: 2);

        for (int i = 0; i < 50; i++)
        {
            Assert.True(intake.Enqueue($"critical-{i}", StreamPriority.Critical, T0));
        }

        Assert.Equal(50, intake.UrgentDepth);
        Assert.Equal(0, intake.Snapshot().DroppedCount);
    }

    [Fact]
    public void Metrics_RecordWaitTimesSeparatelyForUrgentTraffic()
    {
        var intake = new StreamIntake<string>();

        intake.Enqueue("routine", StreamPriority.Normal, T0);
        intake.Enqueue("critical", StreamPriority.Critical, T0.AddMilliseconds(900));

        intake.TryDequeue(T0.AddMilliseconds(1000), out _);
        intake.TryDequeue(T0.AddMilliseconds(1000), out _);

        StreamIntakeMetrics metrics = intake.Snapshot();

        Assert.Equal(100d, metrics.AverageUrgentWaitMs);
        Assert.Equal(1000d, metrics.AverageWaitMs);
        Assert.Equal(2, metrics.TotalProcessed);
        Assert.Equal(1, metrics.UrgentProcessed);
    }

    [Fact]
    public void PeakDepth_RemembersTheWorstBacklog()
    {
        var intake = new StreamIntake<string>();

        for (int i = 0; i < 10; i++)
        {
            intake.Enqueue($"packet-{i}", StreamPriority.Normal, T0);
        }

        Drain(intake);

        Assert.Equal(10, intake.Snapshot().PeakStandardDepth);
        Assert.Equal(0, intake.StandardDepth);
    }

    // Packets arrive on many request threads at once, so nothing may be lost or double-counted
    // when they do.
    [Fact]
    public void ConcurrentArrivals_AreAllAccountedFor()
    {
        var intake = new StreamIntake<int>(capacity: 10_000);

        Parallel.For(0, 2_000, i =>
            intake.Enqueue(i, i % 100 == 0 ? StreamPriority.Critical : StreamPriority.Normal, T0));

        Assert.Equal(2_000, intake.StandardDepth + intake.UrgentDepth);

        int drained = 0;

        while (intake.TryDequeue(T0, out _))
        {
            drained++;
        }

        StreamIntakeMetrics metrics = intake.Snapshot();

        Assert.Equal(2_000, drained);
        Assert.Equal(2_000, metrics.TotalEnqueued);
        Assert.Equal(2_000, metrics.TotalProcessed);
        Assert.Equal(20, metrics.UrgentProcessed);
    }

    [Fact]
    public void Clear_EmptiesBothQueues()
    {
        var intake = new StreamIntake<string>();

        intake.Enqueue("routine", StreamPriority.Normal, T0);
        intake.Enqueue("critical", StreamPriority.Critical, T0);

        intake.Clear();

        Assert.Equal(0, intake.StandardDepth);
        Assert.Equal(0, intake.UrgentDepth);
    }

    private static List<string> Drain(StreamIntake<string> intake)
    {
        var drained = new List<string>();

        while (intake.TryDequeue(T0, out QueuedItem<string> item))
        {
            drained.Add(item.Item);
        }

        return drained;
    }
}
