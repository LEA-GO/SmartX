using SmartX.Api.Hubs;
using SmartX.Core.Contracts;

namespace SmartX.Api.Services;

// Pushes changes to the dashboards over SignalR on a short interval instead of once per
// packet, and only for the nodes that changed.
public sealed class TelemetryBroadcaster : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

    private readonly DeviceRegistry _registry;
    private readonly ITelemetryNotifier _notifier;
    private readonly ILogger<TelemetryBroadcaster> _logger;

    public TelemetryBroadcaster(
        DeviceRegistry registry,
        ITelemetryNotifier notifier,
        ILogger<TelemetryBroadcaster> logger)
    {
        _registry = registry;
        _notifier = notifier;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var ticker = new PeriodicTimer(Interval);

        try
        {
            while (await ticker.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                IReadOnlyList<NodeUpdate> nodes = _registry.DrainNodeUpdates();
                IReadOnlyList<AlertEntry> alerts = _registry.DrainNewAlerts();

                (GatewayStatistics statistics, IReadOnlyList<string> zones, int[][] grid) = _registry.Vitals();

                await _notifier
                    .PublishAsync(
                        new TelemetryBroadcast(nodes, alerts, statistics, zones, grid, DateTimeOffset.UtcNow),
                        stoppingToken)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // Losing the push loop must not take the gateway down; ingestion carries on
            // and the dashboard falls back to its own reconnect.
            _logger.LogError(ex, "The telemetry broadcaster stopped.");
        }
    }
}
