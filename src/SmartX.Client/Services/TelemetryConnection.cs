using Microsoft.AspNetCore.SignalR.Client;
using SmartX.Core.Contracts;

namespace SmartX.Client.Services;

public enum ConnectionState
{
    Disconnected,
    Connecting,
    Live,
}

// The single SignalR connection to the gateway, shared by every page. Pages unsubscribe when
// they close but must not dispose it. It reconnects by itself and reports its state, which the
// header shows.
public sealed class TelemetryConnection : IAsyncDisposable
{
    private readonly HubConnection _connection;
    private readonly SemaphoreSlim _starting = new(1, 1);

    public TelemetryConnection(IWebAssemblyHostEnvironmentAccessor environment)
    {
        _connection = new HubConnectionBuilder()
            .WithUrl(environment.ResolveHubUrl("hubs/telemetry"))
            .WithAutomaticReconnect()
            .Build();

        _connection.On<TelemetryBroadcast>("Telemetry", broadcast => Received?.Invoke(broadcast));
        _connection.On<CommandStreamSnapshot>("CommandStream", snapshot => CommandStream?.Invoke(snapshot));

        _connection.Reconnecting += _ =>
        {
            State = ConnectionState.Connecting;
            StateChanged?.Invoke(State);
            return Task.CompletedTask;
        };

        _connection.Reconnected += _ =>
        {
            State = ConnectionState.Live;
            StateChanged?.Invoke(State);
            return Task.CompletedTask;
        };

        _connection.Closed += _ =>
        {
            State = ConnectionState.Disconnected;
            StateChanged?.Invoke(State);
            return Task.CompletedTask;
        };
    }

    // Raised for every telemetry broadcast, on a background thread.
    public event Action<TelemetryBroadcast>? Received;

    // Raised for every command stream broadcast, on a background thread.
    public event Action<CommandStreamSnapshot>? CommandStream;

    public event Action<ConnectionState>? StateChanged;

    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;

    // Opens the connection, or does nothing if it is already open.
    //
    // Two pages can ask at once — the telemetry workspace and the command stream both want it
    // as they load — so the start is serialised and the second caller finds it running.
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_connection.State != HubConnectionState.Disconnected)
        {
            return;
        }

        await _starting.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (_connection.State != HubConnectionState.Disconnected)
            {
                return;
            }

            State = ConnectionState.Connecting;
            StateChanged?.Invoke(State);

            try
            {
                await _connection.StartAsync(cancellationToken).ConfigureAwait(false);
                State = ConnectionState.Live;
            }
            catch (Exception)
            {
                // The pages still show the state they fetched over HTTP. Failing to connect
                // must not take the console down with it.
                State = ConnectionState.Disconnected;
            }

            StateChanged?.Invoke(State);
        }
        finally
        {
            _starting.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync().ConfigureAwait(false);
        _starting.Dispose();
    }
}

// Supplies the base address, which differs between the browser and tests.
public interface IWebAssemblyHostEnvironmentAccessor
{
    public string ResolveHubUrl(string relativePath);
}

public sealed class HostEnvironmentHubUrlAccessor : IWebAssemblyHostEnvironmentAccessor
{
    private readonly string _baseAddress;

    public HostEnvironmentHubUrlAccessor(string baseAddress) => _baseAddress = baseAddress;

    public string ResolveHubUrl(string relativePath) =>
        new Uri(new Uri(_baseAddress), relativePath).ToString();
}
