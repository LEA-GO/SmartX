using SmartX.Core.Analytics;
using SmartX.Core.Contracts;

namespace SmartX.Core.Tests;

public class AlertListTests
{
    // Numbered alerts, so the order can be read straight off the node labels.
    private static AlertEntry Alert(int number) => new(
        Guid.Parse($"00000000-0000-0000-0000-{number:D12}"),
        "02:CF:12:00:00:01",
        $"N{number}",
        "Farm / Zone",
        NodeHealth.Elevated,
        "Drifting outside its normal range.",
        3.1,
        DateTimeOffset.UnixEpoch.AddSeconds(number),
        Acknowledged: false);

    private static IEnumerable<int> Numbers(IReadOnlyList<AlertEntry> alerts) =>
        alerts.Select(alert => int.Parse(alert.NodeLabel[1..], System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void AnAlertTheSnapshotAlreadyHeldIsNotAddedTwice()
    {
        // The snapshot was read after alert 2 was raised but before it was pushed, so the
        // next push carries it again.
        IReadOnlyList<AlertEntry> fromSnapshot = [Alert(2), Alert(1)];

        IReadOnlyList<AlertEntry> merged = AlertList.MergePushed(fromSnapshot, [Alert(2), Alert(3)], window: 40);

        Assert.Equal([3, 2, 1], Numbers(merged));
        Assert.Equal(merged.Count, merged.Select(alert => alert.Id).Distinct().Count());
    }

    [Fact]
    public void PushedAlertsGoFirstNewestFirstAndTheListKeepsToItsWindow()
    {
        // A push lists alerts in the order they were raised; the feed shows newest first.
        IReadOnlyList<AlertEntry> merged = AlertList.MergePushed([Alert(2), Alert(1)], [Alert(3), Alert(4)], window: 3);

        Assert.Equal([4, 3, 2], Numbers(merged));
    }
}
