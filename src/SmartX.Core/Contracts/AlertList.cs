namespace SmartX.Core.Contracts;

// How the console folds the alerts pushed over SignalR into the list it already holds.
public static class AlertList
{
    // Newest first, trimmed to the window. An alert raised just before the snapshot was read
    // is in the snapshot and then pushed again, so an id the list already holds is skipped:
    // two entries with one id broke the feed's keyed list and stopped the page rendering.
    public static IReadOnlyList<AlertEntry> MergePushed(
        IReadOnlyList<AlertEntry> current,
        IReadOnlyList<AlertEntry> pushed,
        int window)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(pushed);

        var known = new HashSet<Guid>(current.Select(alert => alert.Id));
        AlertEntry[] fresh = [.. pushed.Where(alert => known.Add(alert.Id)).Reverse()];

        if (fresh.Length == 0)
        {
            return current;
        }

        return [.. fresh.Take(window), .. current.Take(Math.Max(0, window - fresh.Length))];
    }
}
