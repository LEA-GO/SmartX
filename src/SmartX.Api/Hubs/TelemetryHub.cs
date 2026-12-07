using Microsoft.AspNetCore.SignalR;
using SmartX.Core.Contracts;

namespace SmartX.Api.Hubs;

// The connection dashboards hold open to receive telemetry as it arrives.
// The hub itself only carries messages out. Nothing is invoked on it by clients, so it has no
// methods: the dashboard fetches its starting state over HTTP and then listens.
public sealed class TelemetryHub : Hub
{
    public const string Route = "/hubs/telemetry";

    // The client-side method name telemetry broadcasts are sent to.
    public const string BroadcastMethod = "Telemetry";

    // The client-side method name the command stream is sent to.
    // A separate message rather than a bigger telemetry one: the tiles update four times a
    // second and the command stream twice, and a page showing only one of them should not have
    // to receive the other.
    public const string CommandStreamMethod = "CommandStream";
}

// Sends a broadcast to every connected dashboard.
public interface ITelemetryNotifier
{
    public Task PublishAsync(TelemetryBroadcast broadcast, CancellationToken cancellationToken = default);

    public Task PublishCommandStreamAsync(
        CommandStreamSnapshot snapshot,
        CancellationToken cancellationToken = default);
}

public sealed class TelemetryNotifier : ITelemetryNotifier
{
    private readonly IHubContext<TelemetryHub> _hub;

    public TelemetryNotifier(IHubContext<TelemetryHub> hub) => _hub = hub;

    public Task PublishAsync(TelemetryBroadcast broadcast, CancellationToken cancellationToken = default) =>
        _hub.Clients.All.SendAsync(TelemetryHub.BroadcastMethod, broadcast, cancellationToken);

    public Task PublishCommandStreamAsync(
        CommandStreamSnapshot snapshot,
        CancellationToken cancellationToken = default) =>
        _hub.Clients.All.SendAsync(TelemetryHub.CommandStreamMethod, snapshot, cancellationToken);
}
