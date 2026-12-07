using SmartX.Core.Faults;

namespace SmartX.Core.Tests;

// Covers the set that stops the same fault being reported over and over. A node that has
// dropped off the mesh is noticed again on every sweep, so without this the alert feed would
// fill with copies of one event.
public sealed class ActiveFaultSetTests
{
    private const string Probe = "A4:CF:12:9B:04:7E";
    private const string Meter = "A4:CF:12:9B:04:02";

    private static readonly DateTimeOffset T0 = new(2026, 10, 14, 9, 0, 0, TimeSpan.Zero);

    private static FaultEntry Fault(string mac, FaultKind kind, DateTimeOffset at, string message = "fault") =>
        new(mac, kind, message, at);

    [Fact]
    public void FirstReport_RaisesTheFault()
    {
        var faults = new ActiveFaultSet();

        Assert.True(faults.TryRaise(Fault(Probe, FaultKind.Disconnected, T0)));
        Assert.Equal(1, faults.Count);
        Assert.Equal(1, faults.TotalRaised);
        Assert.True(faults.IsActive(Probe, FaultKind.Disconnected));
    }

    // The behaviour the set exists for.
    [Fact]
    public void RepeatReports_AreSuppressed()
    {
        var faults = new ActiveFaultSet();
        faults.TryRaise(Fault(Probe, FaultKind.Disconnected, T0));

        for (int i = 1; i <= 20; i++)
        {
            Assert.False(faults.TryRaise(Fault(Probe, FaultKind.Disconnected, T0.AddSeconds(i))));
        }

        Assert.Equal(1, faults.Count);
        Assert.Equal(20, faults.SuppressedDuplicates);
    }

    // A repeat must not restart the clock, or "offline for 20 minutes" would read as "offline
    // for one second" for as long as the node stayed down.
    [Fact]
    public void RepeatReport_KeepsTheOriginalStartTime()
    {
        var faults = new ActiveFaultSet();
        faults.TryRaise(Fault(Probe, FaultKind.Disconnected, T0, "first"));
        faults.TryRaise(Fault(Probe, FaultKind.Disconnected, T0.AddMinutes(20), "later"));

        Assert.True(faults.TryGet(Probe, FaultKind.Disconnected, out FaultEntry stored));
        Assert.Equal(T0, stored.RaisedUtc);
        Assert.Equal("first", stored.Message);
    }

    // Two different faults on one node are two faults, not a duplicate.
    [Fact]
    public void DifferentFaultKindsOnOneNode_AreTrackedSeparately()
    {
        var faults = new ActiveFaultSet();

        Assert.True(faults.TryRaise(Fault(Probe, FaultKind.Disconnected, T0)));
        Assert.True(faults.TryRaise(Fault(Probe, FaultKind.Critical, T0)));

        Assert.Equal(2, faults.Count);
    }

    [Fact]
    public void AddressCaseDoesNotCreateASecondFault()
    {
        var faults = new ActiveFaultSet();

        Assert.True(faults.TryRaise(Fault(Probe, FaultKind.Critical, T0)));
        Assert.False(faults.TryRaise(Fault(Probe.ToLowerInvariant(), FaultKind.Critical, T0)));

        Assert.Equal(1, faults.Count);
    }

    [Fact]
    public void Clear_RemovesTheFaultAndReportsWhetherItWasStanding()
    {
        var faults = new ActiveFaultSet();
        faults.TryRaise(Fault(Probe, FaultKind.OutOfRange, T0));

        Assert.True(faults.Clear(Probe, FaultKind.OutOfRange));
        Assert.False(faults.Clear(Probe, FaultKind.OutOfRange));
        Assert.Equal(0, faults.Count);
        Assert.Equal(1, faults.TotalCleared);
    }

    [Fact]
    public void DisconnectedNodes_ListsOnlyNodesThatAreOffTheAir()
    {
        var faults = new ActiveFaultSet();
        faults.TryRaise(Fault(Probe, FaultKind.Disconnected, T0));
        faults.TryRaise(Fault(Meter, FaultKind.Critical, T0));

        Assert.Equal([Probe], faults.DisconnectedNodes());
    }

    // The sweep hands over whichever nodes are silent now, and the set works out what changed
    // rather than the caller comparing collections by hand.
    [Fact]
    public void Reconcile_RaisesNewSilenceAndClearsRecoveredNodes()
    {
        var faults = new ActiveFaultSet();

        faults.ReconcileDisconnected([Probe, Meter], T0);
        Assert.Equal(2, faults.Count);

        IReadOnlyList<string> recovered = faults.ReconcileDisconnected([Meter], T0.AddSeconds(30));

        Assert.Equal([Probe], recovered);
        Assert.False(faults.IsActive(Probe, FaultKind.Disconnected));
        Assert.True(faults.IsActive(Meter, FaultKind.Disconnected));
    }

    // Reconciling an unchanged fleet changes nothing and raises nothing new.
    [Fact]
    public void Reconcile_WithTheSameNodes_RaisesNothingFurther()
    {
        var faults = new ActiveFaultSet();
        faults.ReconcileDisconnected([Probe], T0);

        IReadOnlyList<string> recovered = faults.ReconcileDisconnected([Probe], T0.AddSeconds(5));

        Assert.Empty(recovered);
        Assert.Equal(1, faults.Count);
        Assert.Equal(1, faults.TotalRaised);
        Assert.Equal(1, faults.SuppressedDuplicates);
    }

    [Fact]
    public void Snapshot_IsOrderedByWhenEachFaultStarted()
    {
        var faults = new ActiveFaultSet();
        faults.TryRaise(Fault(Meter, FaultKind.Critical, T0.AddMinutes(5)));
        faults.TryRaise(Fault(Probe, FaultKind.Disconnected, T0));

        Assert.Equal([Probe, Meter], faults.Snapshot().Select(f => f.MacAddress));
    }
}
