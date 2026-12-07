using SmartX.Api.Hubs;
using SmartX.Core.Contracts;

namespace SmartX.Api.Services;

// Keeps the fault list honest and pushes the command stream to connected dashboards.

// A node going quiet produces no packet, so nothing on the ingestion path can notice it;
// like the fleet sweep, this has to run on a timer to see an absence. Twice a second is
// enough: commands are issued at human pace, and the suggestion panel would only flicker if
// it were rebuilt faster.
public sealed class CommandStreamService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    private readonly DeviceRegistry _registry;
    private readonly FaultTracker _faults;
    private readonly CommandStreamView _view;
    private readonly ITelemetryNotifier _notifier;
    private readonly ILogger<CommandStreamService> _logger;

    public CommandStreamService(
        DeviceRegistry registry,
        FaultTracker faults,
        CommandStreamView view,
        ITelemetryNotifier notifier,
        ILogger<CommandStreamService> logger)
    {
        _registry = registry;
        _faults = faults;
        _view = view;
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
                DateTimeOffset now = DateTimeOffset.UtcNow;

                _faults.EvaluateAll(_registry.LiveStates(), now);

                CommandStreamSnapshot snapshot = _view.Build(now);

                await _notifier.PublishCommandStreamAsync(snapshot, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The command stream broadcaster stopped.");
        }
    }
}
