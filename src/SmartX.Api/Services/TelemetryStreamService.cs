using SmartX.Core.Contracts;
using SmartX.Core.Realtime;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Services;

// Drains the intake into the registry, the node timelines and the fault list. One thread on
// purpose: more would only fight over the same locks and lose the queue order.
public sealed class TelemetryStreamService : BackgroundService
{
    private readonly TelemetryIntake _intake;
    private readonly DeviceRegistry _registry;
    private readonly HistoryStore _history;
    private readonly FaultTracker _faults;
    private readonly ILogger<TelemetryStreamService> _logger;

    public TelemetryStreamService(
        TelemetryIntake intake,
        DeviceRegistry registry,
        HistoryStore history,
        FaultTracker faults,
        ILogger<TelemetryStreamService> logger)
    {
        _intake = intake;
        _registry = registry;
        _history = history;
        _faults = faults;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await _intake.WaitForArrivalAsync(stoppingToken).ConfigureAwait(false);

                while (_intake.TryTake(DateTimeOffset.UtcNow, out QueuedItem<TelemetryIngestRequest> queued))
                {
                    Process(queued.Item, DateTimeOffset.UtcNow);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // Without this the processor would die quietly and nothing would be stored
            // again, so it is logged loudly.
            _logger.LogError(ex, "The telemetry stream processor stopped.");
        }
    }

    private void Process(TelemetryIngestRequest request, DateTimeOffset nowUtc)
    {
        string? error = _registry.Ingest(request, nowUtc);

        if (error is not null)
        {
            // The endpoint already told the device; one bad node must not stop the stream.
            _logger.LogDebug("Rejected a queued packet: {Error}", error);
            return;
        }

        if (!MacAddress.TryParse(request.MacAddress, out MacAddress address)
            || _registry.LiveState(address) is not { } device)
        {
            return;
        }

        _history.Record(address, request.TimestampUtc ?? nowUtc, request.Value, device.Health);
        _faults.Evaluate(device, nowUtc);
    }
}
