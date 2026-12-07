using SmartX.Core.Commands;
using SmartX.Core.Faults;
using SmartX.Core.Intelligence;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Services;

// Replays a short sample history into the suggestion engine at start-up, so a new gateway has
// learned something to show. Only runs when Gateway:SeedSuggestionHistory is true.
public sealed class SuggestionSeeder : BackgroundService
{
    private const int Cycles = 6;

    private static readonly TimeSpan BetweenIncidents = TimeSpan.FromMinutes(12);

    private readonly DeviceRegistry _registry;
    private readonly SuggestionService _suggestions;
    private readonly GatewayOptions _options;
    private readonly ILogger<SuggestionSeeder> _logger;

    public SuggestionSeeder(
        DeviceRegistry registry,
        SuggestionService suggestions,
        GatewayOptions options,
        ILogger<SuggestionSeeder> logger)
    {
        _registry = registry;
        _suggestions = suggestions;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.SeedSuggestionHistory)
        {
            _logger.LogInformation("Suggestion history seeding is off; the engine will learn from use.");
            return;
        }

        try
        {
            // The simulator registers the nodes a moment after start-up, and a history
            // against nodes that do not exist would suggest nothing useful.
            using var ticker = new PeriodicTimer(TimeSpan.FromMilliseconds(500));

            for (int attempt = 0; attempt < 60; attempt++)
            {
                if (_registry.Count > 0)
                {
                    break;
                }

                if (!await ticker.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                {
                    return;
                }
            }

            if (_registry.Count == 0)
            {
                _logger.LogInformation("No nodes registered, so no suggestion history was seeded.");
                return;
            }

            int incidents = Seed(DateTimeOffset.UtcNow);

            _logger.LogInformation("Seeded the suggestion engine with {Incidents} past incidents.", incidents);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    // A moisture node going critical, the operator opening the valve in the same zone, and
    // a meter that keeps dropping off being muted while it is worked on.
    private int Seed(DateTimeOffset nowUtc)
    {
        IReadOnlyList<DeviceLiveState> devices = _registry.LiveStates();

        DeviceLiveState? probe = FirstOrNone(devices, d => d.Category == SensorCategory.Environmental);

        DeviceLiveState? valve = probe is { } dry
            ? FirstOrNone(devices, d =>
                d.Category == SensorCategory.Actuator
                && string.Equals(d.Zone, dry.Zone, StringComparison.OrdinalIgnoreCase))
            : null;

        // Any actuator will do if none shares the probe's zone.
        valve ??= FirstOrNone(devices, d => d.Category == SensorCategory.Actuator);

        DeviceLiveState? meter = FirstOrNone(devices, d => d.Category == SensorCategory.PowerConsumption);

        var history = new List<OperatorAction>();
        int incidents = 0;

        for (int cycle = 0; cycle < Cycles; cycle++)
        {
            DateTimeOffset at = nowUtc - (BetweenIncidents * (Cycles - cycle));

            if (probe is { } dryNode && valve is { } pumpValve)
            {
                history.Add(Fault(FaultKind.Critical, dryNode.MacAddress, at));
                history.Add(Search(dryNode.NodeLabel, at.AddSeconds(8)));
                history.Add(Command(CommandKind.OpenValve, pumpValve.MacAddress, at.AddSeconds(25)));
                incidents++;
            }

            // The flaky meter is only worked on every other shift, which keeps its pattern
            // weaker than the watering one and gives the ranking something to order.
            if (meter is { } flaky && cycle % 2 == 0)
            {
                DateTimeOffset later = at.AddMinutes(4);
                history.Add(Fault(FaultKind.Disconnected, flaky.MacAddress, later));
                history.Add(Command(CommandKind.MuteAlerts, flaky.MacAddress, later.AddSeconds(30)));
                incidents++;
            }
        }

        _suggestions.Train(history);
        return incidents;
    }

    // FirstOrDefault over a struct hands back a blank device rather than nothing, and a
    // history seeded against a device with no address teaches the engine to suggest
    // commands that cannot be carried out.
    private static DeviceLiveState? FirstOrNone(
        IReadOnlyList<DeviceLiveState> devices,
        Func<DeviceLiveState, bool> predicate)
    {
        foreach (DeviceLiveState device in devices)
        {
            if (predicate(device))
            {
                return device;
            }
        }

        return null;
    }

    private static OperatorAction Fault(FaultKind kind, string mac, DateTimeOffset at) =>
        new(ActionKind.Fault, ActionToken.ForFault(kind.ToString(), mac), mac, at);

    private static OperatorAction Command(CommandKind kind, string mac, DateTimeOffset at) =>
        new(ActionKind.Command, ActionToken.ForCommand(kind, mac), mac, at);

    private static OperatorAction Search(string term, DateTimeOffset at) =>
        new(ActionKind.Search, ActionToken.ForSearch(term), null, at);
}
