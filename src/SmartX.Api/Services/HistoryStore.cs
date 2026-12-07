using System.Collections.Concurrent;
using SmartX.Core.Analytics;
using SmartX.Core.History;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Services;

// Every node's timeline, one sorted log per device. The outer map is keyed by MAC address,
// so finding the log for an arriving packet is a single hash lookup rather than a search.
public sealed class HistoryStore
{
    private readonly ConcurrentDictionary<MacAddress, SensorTimeline> _histories = new();

    public int TrackedDevices => _histories.Count;

    public long TotalPoints => _histories.Values.Sum(history => (long)history.Count);

    public void Record(MacAddress address, DateTimeOffset timestampUtc, double value, NodeHealth health) =>
        _histories.GetOrAdd(address, static _ => new SensorTimeline())
            .Add(timestampUtc, value, health);

    public IReadOnlyList<TelemetryPoint> Range(
        MacAddress address,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        int maxPoints = 0) =>
        _histories.TryGetValue(address, out SensorTimeline? history)
            ? history.Range(fromUtc, toUtc, maxPoints)
            : [];

    public int CountFor(MacAddress address) =>
        _histories.TryGetValue(address, out SensorTimeline? history) ? history.Count : 0;

    public void Forget(MacAddress address) => _histories.TryRemove(address, out _);
}
