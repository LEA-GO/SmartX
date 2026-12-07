using SmartX.Core.Analytics;
using SmartX.Core.Contracts;
using SmartX.Core.Realtime;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Services;

// Takes each arriving packet, decides how urgent it is and queues it, so the device gets an
// answer straight away. Urgency is decided here because it cannot change once a packet is queued.
public sealed class TelemetryIntake : IDisposable
{
    public const double CriticalSigma = 5d;
    public const double ElevatedSigma = 3d;

    // A hydroponics bed that has lost its water does not stop being an emergency because it
    // has been dry for a while, so this is checked before the statistics.
    public const double CriticalMoisturePercent = 20d;

    private readonly StreamIntake<TelemetryIngestRequest> _queue;
    private readonly SemaphoreSlim _arrived = new(0);
    private readonly DeviceRegistry _registry;
    private readonly ILogger<TelemetryIntake> _logger;

    public TelemetryIntake(DeviceRegistry registry, ILogger<TelemetryIntake> logger)
    {
        _registry = registry;
        _logger = logger;
        _queue = new StreamIntake<TelemetryIngestRequest>();
    }

    public StreamIntakeMetrics Metrics => _queue.Snapshot();

    public int Depth => _queue.StandardDepth + _queue.UrgentDepth;

    public StreamPriority Classify(TelemetryIngestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Category == SensorCategory.Environmental && request.Value <= CriticalMoisturePercent)
        {
            return StreamPriority.Critical;
        }

        // A valve reports open or shut, so its baseline is almost flat and every legitimate
        // opening scores several sigma out. Scoring actuators would fill the priority queue
        // with valves doing their job - the same reason the health monitor skips them.
        if (request.Category == SensorCategory.Actuator)
        {
            return StreamPriority.Normal;
        }

        if (!MacAddress.TryParse(request.MacAddress, out MacAddress address)
            || !_registry.TryScore(address, request.Value, out double zScore, out NodeHealth health))
        {
            // An unknown or unparsable address is rejected during processing. It is not
            // urgent, and it must not get a free pass to the front of the queue.
            return StreamPriority.Normal;
        }

        double magnitude = Math.Abs(zScore);

        if (magnitude >= CriticalSigma || (health == NodeHealth.Anomalous && magnitude >= ElevatedSigma))
        {
            return StreamPriority.Critical;
        }

        return magnitude >= ElevatedSigma ? StreamPriority.Elevated : StreamPriority.Normal;
    }

    // Queues a packet and wakes the processor. Returns the priority it was given, which the
    // endpoint reports back to the device.
    public StreamPriority Accept(TelemetryIngestRequest request, DateTimeOffset nowUtc)
    {
        StreamPriority priority = Classify(request);

        if (!_queue.Enqueue(request, priority, nowUtc))
        {
            _logger.LogWarning(
                "Telemetry intake is full at {Capacity} packets; the oldest routine packet was dropped.",
                _queue.Capacity);
        }

        _arrived.Release();
        return priority;
    }

    // Waits rather than polls, so an idle gateway costs nothing.
    public Task WaitForArrivalAsync(CancellationToken cancellationToken) =>
        _arrived.WaitAsync(cancellationToken);

    public bool TryTake(DateTimeOffset nowUtc, out QueuedItem<TelemetryIngestRequest> item) =>
        _queue.TryDequeue(nowUtc, out item);

    public void Dispose() => _arrived.Dispose();
}
