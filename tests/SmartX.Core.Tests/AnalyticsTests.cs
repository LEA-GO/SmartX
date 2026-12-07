using SmartX.Core.Analytics;

namespace SmartX.Core.Tests;

public sealed class WelfordAccumulatorTests
{
    [Fact]
    public void EmptyAccumulator_ReportsZeroes()
    {
        var accumulator = new WelfordAccumulator();

        Assert.Equal(0, accumulator.Count);
        Assert.Equal(0d, accumulator.Mean);
        Assert.Equal(0d, accumulator.Variance);
        Assert.Equal(0d, accumulator.StandardDeviation);
        Assert.False(accumulator.IsWarm);
    }

    [Fact]
    public void SingleSample_HasThatMeanAndNoVariance()
    {
        var accumulator = new WelfordAccumulator();
        accumulator.Add(42d);

        Assert.Equal(1, accumulator.Count);
        Assert.Equal(42d, accumulator.Mean);
        Assert.Equal(0d, accumulator.Variance);
    }

    // Checked against a worked example for [2, 4, 4, 4, 5, 5, 7, 9].
    [Fact]
    public void MeanAndVariance_MatchTheKnownResult()
    {
        var accumulator = new WelfordAccumulator();
        foreach (double value in new[] { 2d, 4d, 4d, 4d, 5d, 5d, 7d, 9d })
        {
            accumulator.Add(value);
        }

        Assert.Equal(8, accumulator.Count);
        Assert.Equal(5d, accumulator.Mean, precision: 10);

        // Sample variance (n-1 denominator) is 32/7.
        Assert.Equal(32d / 7d, accumulator.Variance, precision: 10);
        Assert.Equal(Math.Sqrt(32d / 7d), accumulator.StandardDeviation, precision: 10);
    }

    // Why Welford is used: these values have a huge mean and a tiny spread, which is the shape
    // where the naive sum-of-squares formula loses its precision.
    [Fact]
    public void RemainsStableWhereTheNaiveFormulaCollapses()
    {
        double[] samples = [1e9 + 4, 1e9 + 7, 1e9 + 13, 1e9 + 16];

        var accumulator = new WelfordAccumulator();
        foreach (double value in samples)
        {
            accumulator.Add(value);
        }

        // Deviations are 4, 7, 13, 16 about a mean of 10, so the sample variance is 30.
        Assert.Equal(30d, accumulator.Variance, precision: 6);

        // The naive one-pass formula, for comparison.
        double sum = 0d, sumOfSquares = 0d;
        foreach (double value in samples)
        {
            sum += value;
            sumOfSquares += value * value;
        }

        int n = samples.Length;
        double naiveVariance = (sumOfSquares - (sum * sum / n)) / (n - 1);

        // The naive figure is not merely imprecise, it is unusable: assert that it
        // misses the true variance by a wide margin.
        Assert.True(
            Math.Abs(naiveVariance - 30d) > 1d,
            $"Expected the naive formula to lose accuracy here, but it returned {naiveVariance}.");
    }

    [Fact]
    public void IsWarm_OnlyAfterTheWarmUpCount()
    {
        var accumulator = new WelfordAccumulator();

        for (int i = 0; i < WelfordAccumulator.WarmUpSamples - 1; i++)
        {
            accumulator.Add(10d);
            Assert.False(accumulator.IsWarm);
        }

        accumulator.Add(10d);
        Assert.True(accumulator.IsWarm);
    }

    // A cold baseline must never produce a score, or every node alarms at start-up.
    [Fact]
    public void ZScore_IsZeroUntilWarm()
    {
        var accumulator = new WelfordAccumulator();
        accumulator.Add(10d);

        Assert.Equal(0d, accumulator.ZScore(9999d));
    }

    [Fact]
    public void ZScore_MeasuresDeviationsFromTheBaseline()
    {
        var accumulator = new WelfordAccumulator();

        // A baseline alternating 8 and 12: mean 10, sample standard deviation ~2.07.
        for (int i = 0; i < 20; i++)
        {
            accumulator.Add(i % 2 == 0 ? 8d : 12d);
        }

        Assert.Equal(10d, accumulator.Mean, precision: 6);
        Assert.True(accumulator.ZScore(20d) > 4d);
        Assert.True(accumulator.ZScore(0d) < -4d);
        Assert.Equal(0d, accumulator.ZScore(10d), precision: 6);
    }

    // A perfectly flat signal has no spread, and must not divide by zero.
    [Fact]
    public void ZScore_OfAFlatSignal_IsZeroNotInfinity()
    {
        var accumulator = new WelfordAccumulator();
        for (int i = 0; i < 50; i++)
        {
            accumulator.Add(7d);
        }

        double score = accumulator.ZScore(9000d);

        Assert.Equal(0d, score);
        Assert.False(double.IsInfinity(score));
        Assert.False(double.IsNaN(score));
    }

    // A single NaN must not poison the baseline for every subsequent reading.
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NonFiniteReadings_AreDroppedRatherThanAccumulated(double bad)
    {
        var accumulator = new WelfordAccumulator();
        accumulator.Add(10d);
        accumulator.Add(bad);
        accumulator.Add(10d);

        Assert.Equal(2, accumulator.Count);
        Assert.Equal(10d, accumulator.Mean);
        Assert.False(double.IsNaN(accumulator.Mean));
    }

    [Fact]
    public void Reset_ClearsTheBaseline()
    {
        var accumulator = new WelfordAccumulator();
        for (int i = 0; i < 30; i++)
        {
            accumulator.Add(i);
        }

        accumulator.Reset();

        Assert.Equal(0, accumulator.Count);
        Assert.Equal(0d, accumulator.Mean);
        Assert.False(accumulator.IsWarm);
    }

    // Constant time, constant memory: folding a sample must not allocate.
    [Fact]
    public void Add_DoesNotAllocate()
    {
        var accumulator = new WelfordAccumulator();
        for (int i = 0; i < 100; i++)
        {
            accumulator.Add(i);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 100_000; i++)
        {
            accumulator.Add(i);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}

public sealed class NodeHealthMonitorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 2, 10, 0, 0, TimeSpan.Zero);

    private static NodeHealthMonitor Warmed(out DateTimeOffset clock, double baseline = 100d)
    {
        var monitor = new NodeHealthMonitor(TimeSpan.FromSeconds(5));
        clock = T0;

        // A settled baseline with a small, non-zero spread.
        for (int i = 0; i < 40; i++)
        {
            clock = clock.AddMilliseconds(250);
            monitor.Observe(baseline + (i % 2 == 0 ? -1d : 1d), clock);
        }

        return monitor;
    }

    [Fact]
    public void StartsWarmingUp()
    {
        var monitor = new NodeHealthMonitor(TimeSpan.FromSeconds(5));
        Assert.Equal(NodeHealth.WarmingUp, monitor.Health);
    }

    [Fact]
    public void BecomesHealthyOnceTheBaselineIsWarm()
    {
        NodeHealthMonitor monitor = Warmed(out _);
        Assert.Equal(NodeHealth.Healthy, monitor.Health);
    }

    // A single outlier must not raise an alarm. This is the impulse-noise filter: one corrupt
    // packet should never repaint the dashboard.
    [Fact]
    public void SingleSpike_DoesNotAlarm()
    {
        NodeHealthMonitor monitor = Warmed(out DateTimeOffset clock);

        monitor.Observe(100_000d, clock.AddMilliseconds(250));

        Assert.Equal(NodeHealth.Elevated, monitor.Health);
        Assert.NotEqual(NodeHealth.Anomalous, monitor.Health);
    }

    // A sustained deviation must escalate, after the configured number of breaches.
    [Fact]
    public void SustainedDeviation_EscalatesToAnomalous()
    {
        NodeHealthMonitor monitor = Warmed(out DateTimeOffset clock);

        for (int i = 0; i < NodeHealthMonitor.ConsecutiveBreachesToAlarm; i++)
        {
            clock = clock.AddMilliseconds(250);
            monitor.Observe(100_000d, clock);
        }

        Assert.Equal(NodeHealth.Anomalous, monitor.Health);
    }

    // The hysteresis property. A reading parked between the exit and entry thresholds must
    // not flip the state back and forth, or the mosaic strobes.
    [Fact]
    public void ReadingsInsideTheDeadBand_DoNotChangeState()
    {
        NodeHealthMonitor monitor = Warmed(out DateTimeOffset clock);

        // Drive it into alarm.
        for (int i = 0; i < NodeHealthMonitor.ConsecutiveBreachesToAlarm; i++)
        {
            clock = clock.AddMilliseconds(250);
            monitor.Observe(100_000d, clock);
        }

        Assert.Equal(NodeHealth.Anomalous, monitor.Health);

        // Now feed values whose |z| lands between ExitThreshold and EnterThreshold.
        // The target is recomputed each iteration because folding each reading in
        // moves the baseline, and a value fixed once would drift out of the band.
        for (int i = 0; i < 10; i++)
        {
            const double midBand =
                (NodeHealthMonitor.EnterThreshold + NodeHealthMonitor.ExitThreshold) / 2d;

            double target = monitor.Baseline.Mean + (midBand * monitor.Baseline.StandardDeviation);

            clock = clock.AddMilliseconds(250);
            monitor.Observe(target, clock);

            // Neither a breach nor a clear: the state must be left exactly as it was.
            Assert.Equal(NodeHealth.Anomalous, monitor.Health);
        }
    }

    [Fact]
    public void SettledReadings_ClearAnAlarmAfterSeveralPackets()
    {
        NodeHealthMonitor monitor = Warmed(out DateTimeOffset clock);

        for (int i = 0; i < NodeHealthMonitor.ConsecutiveBreachesToAlarm; i++)
        {
            clock = clock.AddMilliseconds(250);
            monitor.Observe(100_000d, clock);
        }

        Assert.Equal(NodeHealth.Anomalous, monitor.Health);

        for (int i = 0; i < NodeHealthMonitor.ConsecutiveClearsToRecover; i++)
        {
            clock = clock.AddMilliseconds(250);
            monitor.Observe(monitor.Baseline.Mean, clock);
        }

        Assert.Equal(NodeHealth.Healthy, monitor.Health);
    }

    // Observe reports transitions only, so the alert ledger never sees a per-packet stream.
    [Fact]
    public void Observe_ReportsOnlyTransitions()
    {
        NodeHealthMonitor monitor = Warmed(out DateTimeOffset clock);
        int transitions = 0;

        for (int i = 0; i < 20; i++)
        {
            clock = clock.AddMilliseconds(250);
            if (monitor.Observe(monitor.Baseline.Mean, clock))
            {
                transitions++;
            }
        }

        Assert.Equal(0, transitions);
    }

    [Fact]
    public void Sweep_MarksASilentNodeDisconnected()
    {
        NodeHealthMonitor monitor = Warmed(out DateTimeOffset clock);

        Assert.True(monitor.Sweep(clock.AddSeconds(30)));
        Assert.Equal(NodeHealth.Disconnected, monitor.Health);
    }

    [Fact]
    public void Sweep_DoesNothingWithinTheGraceWindow()
    {
        NodeHealthMonitor monitor = Warmed(out DateTimeOffset clock);

        Assert.False(monitor.Sweep(clock.AddSeconds(1)));
        Assert.Equal(NodeHealth.Healthy, monitor.Health);
    }

    [Fact]
    public void Sweep_OnANodeThatNeverReported_DoesNothing()
    {
        var monitor = new NodeHealthMonitor(TimeSpan.FromSeconds(5));

        Assert.False(monitor.Sweep(T0.AddHours(1)));
        Assert.Equal(NodeHealth.WarmingUp, monitor.Health);
    }

    // A node that comes back must keep its baseline. Rebuilding it would blind the detector for
    // another warm-up period every time a node briefly drops out.
    [Fact]
    public void RecoveredNode_KeepsItsBaseline()
    {
        NodeHealthMonitor monitor = Warmed(out DateTimeOffset clock);
        long samplesBefore = monitor.Baseline.Count;

        monitor.Sweep(clock.AddSeconds(30));
        Assert.Equal(NodeHealth.Disconnected, monitor.Health);

        DateTimeOffset resumed = clock.AddSeconds(31);
        monitor.Observe(monitor.Baseline.Mean, resumed);
        monitor.Sweep(resumed);

        Assert.Equal(NodeHealth.Healthy, monitor.Health);
        Assert.True(monitor.Baseline.Count > samplesBefore);
        Assert.True(monitor.Baseline.IsWarm);
    }

    [Fact]
    public void LastValueAndTimestamp_TrackTheMostRecentPacket()
    {
        NodeHealthMonitor monitor = Warmed(out DateTimeOffset clock);
        DateTimeOffset stamp = clock.AddMilliseconds(250);

        monitor.Observe(123.5d, stamp);

        Assert.Equal(123.5d, monitor.LastValue);
        Assert.Equal(stamp, monitor.LastSeenUtc);
    }
}
