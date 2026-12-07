using SmartX.Core.Analytics;

namespace SmartX.Core.Tests;

// Covers the two-state signal case, which a plain z-score detector gets wrong.
public sealed class ActuatorHealthTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 2, 10, 0, 0, TimeSpan.Zero);

    // A mostly closed valve settles on a mean near 0.05 and a spread of about 0.22, so a normal
    // opening scored past four sigma. The baseline toggles, because a flat signal would not
    // show the bug (the zero-spread guard returns zero).
    [Fact]
    public void ScoringDeviations_MisreportsAWorkingValveAsAnomalous()
    {
        var monitor = new NodeHealthMonitor(TimeSpan.FromSeconds(5), scoreDeviations: true);
        DateTimeOffset clock = T0;

        // Mostly closed, opening briefly every twentieth sample.
        for (int i = 0; i < 60; i++)
        {
            clock = clock.AddMilliseconds(250);
            monitor.Observe(i % 20 == 0 ? 1d : 0d, clock);
        }

        // Now the valve opens and stays open, which is entirely normal operation.
        for (int i = 0; i < NodeHealthMonitor.ConsecutiveBreachesToAlarm; i++)
        {
            clock = clock.AddMilliseconds(250);
            monitor.Observe(1d, clock);
        }

        Assert.Equal(NodeHealth.Anomalous, monitor.Health);
    }

    // The same sequence, with deviation scoring off, is correctly healthy.
    [Fact]
    public void NotScoringDeviations_TreatsAValveCycleAsHealthy()
    {
        var monitor = new NodeHealthMonitor(TimeSpan.FromSeconds(5), scoreDeviations: false);
        DateTimeOffset clock = T0;

        for (int i = 0; i < 30; i++)
        {
            clock = clock.AddMilliseconds(250);
            monitor.Observe(0d, clock);
        }

        for (int i = 0; i < 10; i++)
        {
            clock = clock.AddMilliseconds(250);
            monitor.Observe(i % 2, clock);
            Assert.Equal(NodeHealth.Healthy, monitor.Health);
            Assert.Equal(0d, monitor.LastZScore);
        }
    }

    // Liveness still matters: a valve that stops reporting is a real fault.
    [Fact]
    public void NotScoringDeviations_StillDetectsDisconnection()
    {
        var monitor = new NodeHealthMonitor(TimeSpan.FromSeconds(5), scoreDeviations: false);
        DateTimeOffset clock = T0;

        for (int i = 0; i < 30; i++)
        {
            clock = clock.AddMilliseconds(250);
            monitor.Observe(i % 2, clock);
        }

        Assert.Equal(NodeHealth.Healthy, monitor.Health);

        Assert.True(monitor.Sweep(clock.AddSeconds(30)));
        Assert.Equal(NodeHealth.Disconnected, monitor.Health);
    }
}
