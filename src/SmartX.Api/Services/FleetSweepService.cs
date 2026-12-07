namespace SmartX.Api.Services;

// Marks silent nodes as disconnected and rolls the activity heatmap forward. A dropout is a
// missing packet, so only something on a timer can notice it.
public sealed class FleetSweepService : BackgroundService
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(1);
    private const int SweepsPerActivityBucket = 5;

    private readonly DeviceRegistry _registry;
    private readonly ILogger<FleetSweepService> _logger;

    public FleetSweepService(DeviceRegistry registry, ILogger<FleetSweepService> logger)
    {
        _registry = registry;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var ticker = new PeriodicTimer(SweepInterval);
        long tick = 0;

        try
        {
            while (await ticker.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                tick++;
                _registry.Sweep(DateTimeOffset.UtcNow);

                if (tick % SweepsPerActivityBucket == 0)
                {
                    _registry.AdvanceActivityWindow();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // An unhandled exception here would stop the host, taking the whole gateway
            // down over a housekeeping fault.
            _logger.LogError(ex, "The fleet sweep failed and has stopped.");
        }
    }
}
