using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using SmartX.Core.Contracts;
using SmartX.Core.Telemetry;
using SmartX.Core.Topology;

namespace SmartX.Client.Services;

// The dashboard's calls to the gateway API.
//
// Every call returns an ApiResult instead of throwing, so a dropped request shows a message on
// the page rather than tearing down the component.
public sealed class SmartXApiClient
{
    // Matches the server: camelCase names, enums by name. Built once, because creating
    // JsonSerializerOptions per call rebuilds its internal cache each time.
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly HttpClient _http;

    public SmartXApiClient(HttpClient http) => _http = http;

    public Task<ApiResult<FleetSnapshot>> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
        GetAsync<FleetSnapshot>("api/fleet/snapshot", cancellationToken);

    public Task<ApiResult<List<SensorProfileDto>>> GetSensorsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<List<SensorProfileDto>>("api/sensors", cancellationToken);

    public Task<ApiResult<GatewayHealth>> GetHealthAsync(CancellationToken cancellationToken = default) =>
        GetAsync<GatewayHealth>("api/gateway/health", cancellationToken);

    public Task<ApiResult<TopologyForestDto>> GetTopologyAsync(CancellationToken cancellationToken = default) =>
        GetAsync<TopologyForestDto>("api/topology", cancellationToken);

    public Task<ApiResult<List<AttachmentDescriptor>>> GetAttachmentsAsync(
        string macAddress,
        CancellationToken cancellationToken = default) =>
        GetAsync<List<AttachmentDescriptor>>(
            $"api/sensors/{Uri.EscapeDataString(macAddress)}/attachments", cancellationToken);

    // Who is signed in, or null when nobody is.
    public Task<OperatorProfileDto?> GetSessionAsync(CancellationToken cancellationToken = default) =>
        GetOrNullAsync<OperatorProfileDto>("api/auth/session", cancellationToken);

    // The session arrives as a cookie the browser stores and attaches itself, so no credential
    // is ever held in the client's own memory.
    public async Task<ApiResult<OperatorProfileDto>> SignInAsync(
        SignInRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            HttpResponseMessage response = await _http
                .PostAsJsonAsync("api/auth/signin", request, JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return ApiResult<OperatorProfileDto>.Fail(
                    await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false));
            }

            OperatorProfileDto? operatorProfile = await response.Content
                .ReadFromJsonAsync<OperatorProfileDto>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            return ApiResult<OperatorProfileDto>.Ok(operatorProfile!);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return ApiResult<OperatorProfileDto>.Fail(NetworkError(ex));
        }
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _http.PostAsync("api/auth/signout", content: null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // The client forgets the session either way, so a failed call here must not
            // leave the operator stuck on a console they cannot use.
        }
    }

    // For endpoints that answer "nothing" with 204 rather than an error, where an absent value
    // is the expected reply and not a failed call.
    private async Task<T?> GetOrNullAsync<T>(string uri, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            HttpResponseMessage response = await _http.GetAsync(uri, cancellationToken).ConfigureAwait(false);

            if (response.StatusCode is HttpStatusCode.NoContent || !response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content
                .ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    public async Task<ApiResult<SensorProfileDto>> RegisterSensorAsync(
        SensorRegistrationRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            HttpResponseMessage response = await _http
                .PostAsJsonAsync("api/sensors", request, JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return ApiResult<SensorProfileDto>.Fail(
                    await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false));
            }

            SensorProfileDto? profile = await response.Content
                .ReadFromJsonAsync<SensorProfileDto>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            return ApiResult<SensorProfileDto>.Ok(profile!);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return ApiResult<SensorProfileDto>.Fail(NetworkError(ex));
        }
    }

    public async Task<ApiResult<bool>> DeleteSensorAsync(
        string macAddress,
        CancellationToken cancellationToken = default)
    {
        try
        {
            HttpResponseMessage response = await _http
                .DeleteAsync($"api/sensors/{Uri.EscapeDataString(macAddress)}", cancellationToken)
                .ConfigureAwait(false);

            return response.IsSuccessStatusCode
                ? ApiResult<bool>.Ok(true)
                : ApiResult<bool>.Fail(await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return ApiResult<bool>.Fail(NetworkError(ex));
        }
    }

    public async Task<bool> AcknowledgeAlertAsync(Guid id, CancellationToken cancellationToken = default)
    {
        try
        {
            HttpResponseMessage response = await _http
                .PostAsync($"api/alerts/{id}/acknowledge", content: null, cancellationToken)
                .ConfigureAwait(false);

            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    public async Task<bool> ClearAcknowledgedAlertsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            HttpResponseMessage response = await _http
                .DeleteAsync("api/alerts/acknowledged", cancellationToken)
                .ConfigureAwait(false);

            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    public async Task<ApiResult<StagingFlushDto>> FlushStagedAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            HttpResponseMessage response = await _http
                .PostAsync("api/telemetry/flush", content: null, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return ApiResult<StagingFlushDto>.Fail(
                    await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false));
            }

            StagingFlushDto? result = await response.Content
                .ReadFromJsonAsync<StagingFlushDto>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            return ApiResult<StagingFlushDto>.Ok(result!);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return ApiResult<StagingFlushDto>.Fail(NetworkError(ex));
        }
    }

    // Sends an uploaded device list to the gateway as plain text. The file is small enough
    // to read in one go, and the gateway wants the contents rather than a stored file.
    public async Task<ApiResult<DeviceImportResponse>> ImportDevicesAsync(
        string deviceList,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var body = new StringContent(deviceList, System.Text.Encoding.UTF8, "text/plain");

            HttpResponseMessage response = await _http
                .PostAsync("api/sensors/import", body, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return ApiResult<DeviceImportResponse>.Fail(
                    await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false));
            }

            DeviceImportResponse? result = await response.Content
                .ReadFromJsonAsync<DeviceImportResponse>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            return result is null
                ? ApiResult<DeviceImportResponse>.Fail(new ApiError("The gateway returned no result.", []))
                : ApiResult<DeviceImportResponse>.Ok(result);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return ApiResult<DeviceImportResponse>.Fail(new ApiError("The gateway is not reachable.", []));
        }
    }

    // Uploads one file as a multipart request. The browser stream is wrapped rather than copied
    // into an array, so the file is sent in chunks.
    public async Task<ApiResult<List<AttachmentDescriptor>>> UploadAttachmentAsync(
        string macAddress,
        string fileName,
        string contentType,
        Stream content,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var form = new MultipartFormDataContent();
            using var fileContent = new StreamContent(content);

            fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(
                string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);

            form.Add(fileContent, "file", fileName);

            HttpResponseMessage response = await _http
                .PostAsync($"api/sensors/{Uri.EscapeDataString(macAddress)}/attachments", form, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return ApiResult<List<AttachmentDescriptor>>.Fail(
                    await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false));
            }

            List<AttachmentDescriptor>? stored = await response.Content
                .ReadFromJsonAsync<List<AttachmentDescriptor>>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            return ApiResult<List<AttachmentDescriptor>>.Ok(stored ?? []);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return ApiResult<List<AttachmentDescriptor>>.Fail(NetworkError(ex));
        }
    }

    // Everything the command stream page shows, in one call.
    public Task<ApiResult<CommandStreamSnapshot>> GetCommandStreamAsync(
        CancellationToken cancellationToken = default) =>
        GetAsync<CommandStreamSnapshot>("api/stream/snapshot", cancellationToken);

    // Finds nodes by text, category or alert state. The gateway records the search, which is
    // what the suggestion engine learns from.
    public Task<ApiResult<DeviceSearchResponse>> SearchDevicesAsync(
        string? query,
        SensorCategory? category,
        string? state,
        int take = 60,
        CancellationToken cancellationToken = default)
    {
        var parameters = new List<string> { $"take={take}" };

        if (!string.IsNullOrWhiteSpace(query))
        {
            parameters.Add($"q={Uri.EscapeDataString(query)}");
        }

        if (category is { } wanted)
        {
            parameters.Add($"category={wanted}");
        }

        if (!string.IsNullOrWhiteSpace(state))
        {
            parameters.Add($"state={Uri.EscapeDataString(state)}");
        }

        return GetAsync<DeviceSearchResponse>(
            $"api/stream/devices?{string.Join('&', parameters)}", cancellationToken);
    }

    // One node's readings between two moments: the AVL tree's range query over HTTP.
    public Task<ApiResult<DeviceHistoryResponse>> GetDeviceHistoryAsync(
        string macAddress,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        int maxPoints = 240,
        CancellationToken cancellationToken = default)
    {
        string from = Uri.EscapeDataString(fromUtc.ToString("o", CultureInfo.InvariantCulture));
        string to = Uri.EscapeDataString(toUtc.ToString("o", CultureInfo.InvariantCulture));

        return GetAsync<DeviceHistoryResponse>(
            $"api/stream/devices/{Uri.EscapeDataString(macAddress)}/history"
            + $"?from={from}&to={to}&maxPoints={maxPoints}",
            cancellationToken);
    }

    public Task<ApiResult<CommandResultDto>> IssueCommandAsync(
        IssueCommandRequest request,
        CancellationToken cancellationToken = default) =>
        PostAsync<CommandResultDto>(
            "api/commands", JsonContent.Create(request, options: JsonOptions), cancellationToken);

    // Runs a command the engine suggested, which also tells it the advice was taken.
    public Task<ApiResult<CommandResultDto>> ApplySuggestionAsync(
        IssueCommandRequest request,
        CancellationToken cancellationToken = default) =>
        PostAsync<CommandResultDto>(
            "api/commands/suggested", JsonContent.Create(request, options: JsonOptions), cancellationToken);

    // The mesh graph with its spanning tree already marked.
    public Task<ApiResult<MeshViewDto>> GetMeshAsync(CancellationToken cancellationToken = default) =>
        GetAsync<MeshViewDto>("api/mesh", cancellationToken);

    public Task<ApiResult<MeshRouteDto>> GetMeshRouteAsync(
        string macAddress,
        CancellationToken cancellationToken = default) =>
        GetAsync<MeshRouteDto>(
            $"api/mesh/route/{Uri.EscapeDataString(macAddress)}", cancellationToken);

    public Task<ApiResult<MeshReachDto>> GetMeshReachAsync(
        string strategy,
        CancellationToken cancellationToken = default) =>
        GetAsync<MeshReachDto>(
            $"api/mesh/reach?strategy={Uri.EscapeDataString(strategy)}", cancellationToken);

    public Task<ApiResult<CommandResultDto>> UndoCommandAsync(CancellationToken cancellationToken = default) =>
        PostAsync<CommandResultDto>("api/commands/undo", content: null, cancellationToken);

    public Task<ApiResult<CommandResultDto>> RedoCommandAsync(CancellationToken cancellationToken = default) =>
        PostAsync<CommandResultDto>("api/commands/redo", content: null, cancellationToken);

    // Pushes an out-of-range reading through the intake, to show the priority queue working.
    public Task<ApiResult<SimulatedAlertResult>> SimulateCriticalAsync(
        string? macAddress = null,
        CancellationToken cancellationToken = default) =>
        PostAsync<SimulatedAlertResult>(
            macAddress is null
                ? "api/stream/simulate/critical"
                : $"api/stream/simulate/critical?mac={Uri.EscapeDataString(macAddress)}",
            content: null,
            cancellationToken);

    private async Task<ApiResult<T>> PostAsync<T>(
        string uri,
        HttpContent? content,
        CancellationToken cancellationToken)
    {
        try
        {
            HttpResponseMessage response = await _http
                .PostAsync(uri, content, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return ApiResult<T>.Fail(await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false));
            }

            T? value = await response.Content
                .ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            return value is null
                ? ApiResult<T>.Fail(new ApiError("The gateway returned an empty response.", []))
                : ApiResult<T>.Ok(value);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return ApiResult<T>.Fail(NetworkError(ex));
        }
    }

    private async Task<ApiResult<T>> GetAsync<T>(string uri, CancellationToken cancellationToken)
    {
        try
        {
            HttpResponseMessage response = await _http.GetAsync(uri, cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return ApiResult<T>.Fail(await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false));
            }

            T? value = await response.Content
                .ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            return value is null
                ? ApiResult<T>.Fail(new ApiError("The gateway returned an empty response.", []))
                : ApiResult<T>.Ok(value);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return ApiResult<T>.Fail(NetworkError(ex));
        }
    }

    private static async Task<ApiError> ReadErrorAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            ApiError? error = await response.Content
                .ReadFromJsonAsync<ApiError>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            if (error is not null && !string.IsNullOrWhiteSpace(error.Title))
            {
                return error;
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // Not the API's error shape, which is expected for a 404 from static files.
        }

        return new ApiError(DescribeStatus(response.StatusCode), []);
    }

    private static string DescribeStatus(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => "That session has ended. Sign in again.",
        HttpStatusCode.NotFound => "The gateway does not know about that resource.",
        HttpStatusCode.Conflict => "That conflicts with the gateway's current state.",
        HttpStatusCode.RequestEntityTooLarge => "That file is larger than the gateway accepts.",
        _ => $"The gateway responded with {(int)status} {status}.",
    };

    private static ApiError NetworkError(Exception ex) => new(
        ex is TaskCanceledException
            ? "The gateway did not respond in time."
            : "Could not reach the gateway. Is the API running?",
        []);
}

// The result of one API call: a value or an error, never an exception.
public sealed class ApiResult<T>
{
    private ApiResult(bool success, T? value, ApiError? error)
    {
        IsSuccess = success;
        Value = value;
        Error = error;
    }

    public bool IsSuccess { get; }

    public T? Value { get; }

    public ApiError? Error { get; }

    public string ErrorMessage => Error?.Title ?? "Unknown error.";

    // Field-level failures, used to mark the matching form controls.
    public IReadOnlyList<FieldError> FieldErrors => Error?.Errors ?? [];

    public static ApiResult<T> Ok(T value) => new(true, value, null);

    public static ApiResult<T> Fail(ApiError error) => new(false, default, error);
}

public sealed record GatewayHealth(
    string Status,
    int RegisteredNodes,
    DateTimeOffset ServerTimeUtc,
    string Version);

public sealed record StagingFlushDto(int Transferred, int ListCapacity, bool ExactlySized);

public sealed record TopologyTreeDto(DeploymentNode Tree, ValidationReport Report);

public sealed record TopologyForestDto(
    List<TopologyTreeDto> Trees,
    int TotalElements,
    int DeepestTier,
    int TotalErrors,
    int TotalWarnings);
