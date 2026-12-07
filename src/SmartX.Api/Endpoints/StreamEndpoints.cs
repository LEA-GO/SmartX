using SmartX.Api.Services;
using SmartX.Core.Analytics;
using SmartX.Core.Commands;
using SmartX.Core.Contracts;
using SmartX.Core.History;
using SmartX.Core.Realtime;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Endpoints;

// The command stream dashboard: what it shows, searches and replays.
public static class StreamEndpoints
{
    // Nodes returned by one search, before the operator narrows it.
    private const int DefaultSearchLimit = 60;

    // Points a timeline request returns unless it asks for fewer.
    private const int DefaultTimelinePoints = 240;

    public static IEndpointRouteBuilder MapStreamEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/stream").WithTags("Command stream");

        group.MapGet("/snapshot", (CommandStreamView view) =>
                Results.Ok(view.Build(DateTimeOffset.UtcNow)))
            .WithName("CommandStreamSnapshot")
            .WithSummary("Everything the command stream page shows, in one call.");

        group.MapGet("/devices", (
            string? q,
            SensorCategory? category,
            string? state,
            int? take,
            DeviceRegistry registry,
            CommandDispatcher commands,
            SuggestionService suggestions) =>
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            IReadOnlyList<DeviceLiveState> devices = registry.LiveStates();
            IReadOnlyDictionary<string, DeviceOverride> overrides = commands.Overrides();

            IEnumerable<DeviceLiveState> matched = devices;

            if (!string.IsNullOrWhiteSpace(q))
            {
                string term = q.Trim();

                matched = matched.Where(device => Matches(device, term));

                // What an operator looks for is the engine's strongest signal about what
                // they are about to do, so every search is recorded.
                suggestions.ObserveSearch(term, now);
            }

            if (category is { } wanted)
            {
                matched = matched.Where(device => device.Category == wanted);
            }

            matched = FilterByState(matched, state, overrides);

            var ordered = matched
                .OrderBy(device => AttentionRank(device.Health))
                .ThenBy(device => device.NodeLabel, StringComparer.OrdinalIgnoreCase)
                .ToList();

            int limit = Math.Clamp(take ?? DefaultSearchLimit, 1, 500);

            IReadOnlyList<DeviceSummaryDto> page =
            [
                .. ordered.Take(limit).Select(device => ToSummary(device, overrides)),
            ];

            return Results.Ok(new DeviceSearchResponse(page, ordered.Count, devices.Count, q));
        })
            .WithName("SearchDevices")
            .WithSummary("Finds nodes by text, category or alert state.");

        group.MapGet("/devices/{mac}/history", (
            string mac,
            DateTimeOffset? from,
            DateTimeOffset? to,
            int? maxPoints,
            DeviceRegistry registry,
            HistoryStore history) =>
        {
            if (!MacAddress.TryParse(mac, out MacAddress address))
            {
                return Results.BadRequest(
                    ApiError.ForField("macAddress", $"'{mac}' is not a valid MAC address."));
            }

            if (registry.LiveState(address) is not { } device)
            {
                return Results.NotFound();
            }

            DateTimeOffset toUtc = to ?? DateTimeOffset.UtcNow;
            DateTimeOffset fromUtc = from ?? toUtc.AddMinutes(-5);

            IReadOnlyList<TelemetryPoint> points = history.Range(
                address, fromUtc, toUtc, Math.Clamp(maxPoints ?? DefaultTimelinePoints, 2, 2_000));

            return Results.Ok(new DeviceHistoryResponse(
                address.ToString(),
                device.NodeLabel,
                device.Category.Unit(),
                fromUtc,
                toUtc,
                history.CountFor(address),
                [.. points.Select(p => new TelemetryPointDto(p.TimestampUtc, p.Value, p.Health))]));
        })
            .WithName("SensorTimeline")
            .WithSummary("A node's stored readings over a time range, in timestamp order.");

        group.MapPost("/simulate/critical", (
            string? mac,
            double? value,
            DeviceRegistry registry,
            TelemetryIntake intake) =>
        {
            DeviceLiveState? target = ResolveTarget(registry, mac);

            if (target is not { } device)
            {
                return Results.BadRequest(ApiError.ForField(
                    "macAddress",
                    mac is null
                        ? "No nodes are registered, so there is nothing to alert on."
                        : $"Device {mac} is not registered."));
            }

            double reading = value ?? CriticalReadingFor(device);
            int queuedAhead = intake.Metrics.StandardDepth;

            var packet = new TelemetryIngestRequest(
                device.MacAddress, device.Category, reading, DateTimeOffset.UtcNow);

            StreamPriority priority = intake.Accept(packet, DateTimeOffset.UtcNow);

            return Results.Ok(new SimulatedAlertResult(
                device.MacAddress,
                device.NodeLabel,
                reading,
                priority,
                queuedAhead,
                priority == StreamPriority.Normal
                    ? "This reading was not unusual enough to overtake the queue."
                    : $"Queued as {priority}, ahead of {queuedAhead} routine " +
                      $"{(queuedAhead == 1 ? "packet" : "packets")} already waiting."));
        })
            .WithName("SimulateCriticalAlert")
            .WithSummary("Pushes an out-of-range reading through the intake to show the priority queue working.");

        return app;
    }

    private static bool Matches(DeviceLiveState device, string term) =>
        device.NodeLabel.Contains(term, StringComparison.OrdinalIgnoreCase)
        || device.MacAddress.Contains(term, StringComparison.OrdinalIgnoreCase)
        || device.Zone.Contains(term, StringComparison.OrdinalIgnoreCase)
        || device.Placement.Contains(term, StringComparison.OrdinalIgnoreCase)
        || device.Category.DisplayName().Contains(term, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<DeviceLiveState> FilterByState(
        IEnumerable<DeviceLiveState> devices,
        string? state,
        IReadOnlyDictionary<string, DeviceOverride> overrides) => state?.ToLowerInvariant() switch
        {
            "alerting" => devices.Where(d => d.Health is NodeHealth.Elevated or NodeHealth.Anomalous),
            "critical" => devices.Where(d => d.Health == NodeHealth.Anomalous),
            "offline" => devices.Where(d => d.Health == NodeHealth.Disconnected),
            "healthy" => devices.Where(d => d.Health == NodeHealth.Healthy),
            "overridden" => devices.Where(d => overrides.ContainsKey(d.MacAddress)),
            _ => devices,
        };

    // Whatever needs attention first comes first, as on the telemetry mosaic.
    private static int AttentionRank(NodeHealth health) => health switch
    {
        NodeHealth.Anomalous => 0,
        NodeHealth.Elevated => 1,
        NodeHealth.Disconnected => 2,
        _ => 3,
    };

    private static DeviceSummaryDto ToSummary(
        DeviceLiveState device,
        IReadOnlyDictionary<string, DeviceOverride> overrides)
    {
        DeviceOverride held = overrides.TryGetValue(device.MacAddress, out DeviceOverride found)
            ? found
            : DeviceOverride.None;

        return new DeviceSummaryDto(
            device.MacAddress,
            device.NodeLabel,
            device.Zone,
            device.Placement,
            device.Category,
            device.Category.DisplayName(),
            device.Category.Unit(),
            device.Health,
            Math.Round(device.LastValue, 2),
            Math.Round(device.ZScore, 2),
            device.LastSeenUtc,
            DeviceOverrideDto.From(held),
            device.AcceptsCommands);
    }

    private static DeviceLiveState? ResolveTarget(DeviceRegistry registry, string? mac)
    {
        IReadOnlyList<DeviceLiveState> devices = registry.LiveStates();

        if (string.IsNullOrWhiteSpace(mac))
        {
            // A moisture probe makes the clearest demonstration, because a dry bed is
            // critical on the domain rule as well as on its statistics.
            foreach (DeviceLiveState device in devices)
            {
                if (device.Category == SensorCategory.Environmental)
                {
                    return device;
                }
            }

            return devices.Count > 0 ? devices[0] : null;
        }

        return MacAddress.TryParse(mac, out MacAddress address)
            ? registry.LiveState(address)
            : null;
    }

    // A reading nobody could mistake for normal, in the node's own units.
    private static double CriticalReadingFor(DeviceLiveState device) => device.Category switch
    {
        SensorCategory.Environmental => 2.5d,
        SensorCategory.PowerConsumption => Math.Max(device.LastValue, 1d) * 12d,
        _ => 1d,
    };
}
