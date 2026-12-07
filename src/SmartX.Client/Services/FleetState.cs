using SmartX.Core.Contracts;

namespace SmartX.Client.Services;

// The fleet as the console holds it, shared by every page so changing pages does not refetch
// it. Changed is raised on a background thread, so pages re-render through InvokeAsync.
public sealed class FleetState : IDisposable
{
    // Alerts kept on the client, matching what the snapshot sends.
    private const int AlertWindow = 40;

    private readonly SmartXApiClient _api;
    private readonly TelemetryConnection _stream;
    private readonly Dictionary<string, NodeView> _nodes = [];
    private readonly SemaphoreSlim _loading = new(1, 1);

    public FleetState(SmartXApiClient api, TelemetryConnection stream)
    {
        _api = api;
        _stream = stream;

        _stream.Received += OnBroadcast;
        _stream.StateChanged += OnConnectionStateChanged;
    }

    // Raised whenever the fleet, the alerts or the counters have moved.
    public event Action? Changed;

    public IReadOnlyDictionary<string, NodeView> Nodes => _nodes;

    public IReadOnlyList<AlertEntry> Alerts { get; private set; } = [];

    public IReadOnlyList<SensorProfileDto> Profiles { get; private set; } = [];

    public GatewayStatistics? Statistics { get; private set; }

    public IReadOnlyList<string> Zones { get; private set; } = [];

    public int[][] ActivityGrid { get; private set; } = [];

    public DateTimeOffset ServerTimeUtc { get; private set; } = DateTimeOffset.UtcNow;

    public ConnectionState ConnectionState => _stream.State;

    // True once the first full snapshot has arrived.
    public bool IsLoaded { get; private set; }

    public string? Error { get; private set; }

    // Loads the fleet if it has not been loaded yet, and makes sure the live connection is
    // running. Safe to call from every page that needs the fleet.
    public async Task EnsureLoadedAsync()
    {
        if (!IsLoaded)
        {
            await ReloadAsync().ConfigureAwait(false);
        }

        await _stream.StartAsync().ConfigureAwait(false);
    }

    // Fetches the whole fleet again, after something was registered or removed.
    public async Task ReloadAsync()
    {
        await _loading.WaitAsync().ConfigureAwait(false);

        try
        {
            ApiResult<FleetSnapshot> snapshot = await _api.GetSnapshotAsync().ConfigureAwait(false);

            if (snapshot is { IsSuccess: true, Value: { } fleet })
            {
                _nodes.Clear();

                foreach (NodeSnapshot node in fleet.Nodes)
                {
                    _nodes[node.MacAddress] = NodeView.From(node);
                }

                Alerts = fleet.Alerts;
                Statistics = fleet.Statistics;
                Zones = fleet.Zones;
                ActivityGrid = fleet.ActivityGrid;
                ServerTimeUtc = fleet.ServerTimeUtc;
                Error = null;
                IsLoaded = true;
            }
            else
            {
                Error = snapshot.ErrorMessage;
            }

            ApiResult<List<SensorProfileDto>> profiles = await _api.GetSensorsAsync().ConfigureAwait(false);

            if (profiles.IsSuccess)
            {
                Profiles = profiles.Value ?? [];
            }
        }
        finally
        {
            _loading.Release();
        }

        Changed?.Invoke();
    }

    // Refreshes only the registered profiles, after a registration or removal.
    public async Task ReloadProfilesAsync()
    {
        ApiResult<List<SensorProfileDto>> profiles = await _api.GetSensorsAsync().ConfigureAwait(false);

        if (profiles.IsSuccess)
        {
            Profiles = profiles.Value ?? [];
            Changed?.Invoke();
        }
    }

    public NodeView? Node(string macAddress) =>
        _nodes.TryGetValue(macAddress, out NodeView? node) ? node : null;

    public void Dispose()
    {
        _stream.Received -= OnBroadcast;
        _stream.StateChanged -= OnConnectionStateChanged;
        _loading.Dispose();
    }

    private void OnBroadcast(TelemetryBroadcast broadcast)
    {
        foreach (NodeUpdate update in broadcast.Nodes)
        {
            if (_nodes.TryGetValue(update.MacAddress, out NodeView? node))
            {
                node.Apply(update);
            }
        }

        if (broadcast.Alerts.Count > 0)
        {
            Alerts = AlertList.MergePushed(Alerts, broadcast.Alerts, AlertWindow);
        }

        Statistics = broadcast.Statistics;
        Zones = broadcast.Zones;
        ActivityGrid = broadcast.ActivityGrid;
        ServerTimeUtc = broadcast.ServerTimeUtc;
        Error = null;

        Changed?.Invoke();
    }

    private void OnConnectionStateChanged(ConnectionState state) => Changed?.Invoke();

    // Marks one alert acknowledged locally, so the feed answers immediately.
    public void MarkAcknowledged(Guid id) =>
        Alerts = [.. Alerts.Select(alert => alert.Id == id ? alert with { Acknowledged = true } : alert)];

    public void DropAcknowledged() =>
        Alerts = [.. Alerts.Where(alert => !alert.Acknowledged)];
}
