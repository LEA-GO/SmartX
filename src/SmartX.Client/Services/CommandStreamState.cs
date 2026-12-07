using SmartX.Core.Contracts;

namespace SmartX.Client.Services;

// The command stream as the console holds it: log, queue counters, faults and suggestions.
// Kept for the life of the app like FleetState, so going back to the page shows it at once.
public sealed class CommandStreamState : IDisposable
{
    private readonly SmartXApiClient _api;
    private readonly TelemetryConnection _stream;
    private readonly SemaphoreSlim _loading = new(1, 1);

    public CommandStreamState(SmartXApiClient api, TelemetryConnection stream)
    {
        _api = api;
        _stream = stream;

        _stream.CommandStream += OnSnapshot;
    }

    public event Action? Changed;

    public CommandStreamSnapshot? Snapshot { get; private set; }

    public bool IsLoaded => Snapshot is not null;

    public string? Error { get; private set; }

    public async Task EnsureLoadedAsync()
    {
        if (!IsLoaded)
        {
            await RefreshAsync().ConfigureAwait(false);
        }

        await _stream.StartAsync().ConfigureAwait(false);
    }

    // Fetches the stream again. Used on load and straight after a command, so the log and the
    // undo button answer at once rather than on the next push.
    public async Task RefreshAsync()
    {
        await _loading.WaitAsync().ConfigureAwait(false);

        try
        {
            ApiResult<CommandStreamSnapshot> result = await _api.GetCommandStreamAsync().ConfigureAwait(false);

            if (result is { IsSuccess: true, Value: { } snapshot })
            {
                Snapshot = snapshot;
                Error = null;
            }
            else
            {
                Error = result.ErrorMessage;
            }
        }
        finally
        {
            _loading.Release();
        }

        Changed?.Invoke();
    }

    public void Dispose()
    {
        _stream.CommandStream -= OnSnapshot;
        _loading.Dispose();
    }

    private void OnSnapshot(CommandStreamSnapshot snapshot)
    {
        Snapshot = snapshot;
        Error = null;
        Changed?.Invoke();
    }
}
