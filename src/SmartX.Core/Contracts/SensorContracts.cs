using SmartX.Core.Analytics;
using SmartX.Core.Telemetry;

namespace SmartX.Core.Contracts;

// A sensor registration as sent from the dashboard. The MAC is a string here because this is
// what the operator typed, including anything malformed the validator needs to report on.
public sealed record SensorRegistrationRequest(
    string MacAddress,
    string Facility,
    string Zone,
    string? SubZone,
    string NodeLabel,
    SensorCategory Category,
    int ReportingIntervalMs);

public sealed record SensorProfileDto(
    string MacAddress,
    string Facility,
    string Zone,
    string? SubZone,
    string NodeLabel,
    SensorCategory Category,
    string CategoryName,
    string Unit,
    int ReportingIntervalMs,
    DateTimeOffset RegisteredUtc,
    bool IsSimulated,
    int AttachmentCount)
{
    public string Placement => string.IsNullOrWhiteSpace(SubZone)
        ? $"{Facility} / {Zone}"
        : $"{Facility} / {Zone} / {SubZone}";
}

// A reading as a node sends it. Value arrives as a double and is narrowed to the category's
// own payload type; TimestampUtc is when the node sampled, or null to stamp on arrival.
public sealed record TelemetryIngestRequest(
    string MacAddress,
    SensorCategory Category,
    double Value,
    DateTimeOffset? TimestampUtc);

// The live state of one node, as shown by one tile on the dashboard. ZScore is how far the
// last reading sits from this node's own baseline, and Window holds the recent readings,
// oldest first, for the sparkline.
public sealed record NodeSnapshot(
    string MacAddress,
    string NodeLabel,
    string Placement,
    string Zone,
    SensorCategory Category,
    string Unit,
    NodeHealth Health,
    double LastValue,
    double ZScore,
    double Mean,
    double StandardDeviation,
    long SampleCount,
    DateTimeOffset? LastSeenUtc,
    IReadOnlyList<double> Window);

// An entry in the alert list shown to the operator.
public sealed record AlertEntry(
    Guid Id,
    string MacAddress,
    string NodeLabel,
    string Placement,
    NodeHealth Health,
    string Message,
    double ZScore,
    DateTimeOffset RaisedUtc,
    bool Acknowledged);

// The gateway-wide figures behind the dashboard's summary row. JaggedSlots is what the
// staging buffer actually allocated and RectangularSlots what a rectangular array would have
// needed for the same batches; TotalPowerWatts is the combined draw across every meter,
// summed with MeterReading's + operator.
public sealed record GatewayStatistics(
    int RegisteredNodes,
    int HealthyNodes,
    int AnomalousNodes,
    int DisconnectedNodes,
    int WarmingUpNodes,
    long TotalPacketsIngested,
    double PacketsPerSecond,
    int StagedBatches,
    int StagedPackets,
    int JaggedSlots,
    int RectangularSlots,
    double TotalPowerWatts,
    int PowerMeterCount,
    double UptimeSeconds)
{
    public double JaggedSavingPercent => RectangularSlots == 0
        ? 0d
        : (RectangularSlots - JaggedSlots) * 100d / RectangularSlots;
}

// The full fleet state, fetched once when the dashboard loads.
public sealed record FleetSnapshot(
    IReadOnlyList<NodeSnapshot> Nodes,
    IReadOnlyList<AlertEntry> Alerts,
    GatewayStatistics Statistics,
    IReadOnlyList<string> Zones,
    int[][] ActivityGrid,
    DateTimeOffset ServerTimeUtc);

// One node's changed values, pushed over SignalR. Carries no reading history: the dashboard
// already holds the window and appends LastValue to it.
public sealed record NodeUpdate(
    string MacAddress,
    NodeHealth Health,
    double LastValue,
    double ZScore,
    double Mean,
    double StandardDeviation,
    long SampleCount,
    DateTimeOffset? LastSeenUtc);

// What has changed since the last push. Only nodes that actually moved are included, so a quiet
// fleet sends almost nothing.
public sealed record TelemetryBroadcast(
    IReadOnlyList<NodeUpdate> Nodes,
    IReadOnlyList<AlertEntry> Alerts,
    GatewayStatistics Statistics,
    IReadOnlyList<string> Zones,
    int[][] ActivityGrid,
    DateTimeOffset ServerTimeUtc);

// An attachment held against a node. SizeBytes is the original file's size, before
// encryption.
public sealed record AttachmentDescriptor(
    Guid Id,
    string MacAddress,
    string FileName,
    string ContentType,
    long SizeBytes,
    string Sha256,
    DateTimeOffset UploadedUtc,
    bool Encrypted);

// One validation failure. Field matches the form control's name so the client can show the
// message in place.
public sealed record FieldError(string Field, string Message);

public sealed record ApiError(string Title, IReadOnlyList<FieldError> Errors)
{
    public static ApiError ForField(string field, string message) =>
        new("The submitted sensor record is not valid.", [new FieldError(field, message)]);
}

// What happened to one line of an uploaded device list.
public sealed record ImportedDeviceDto(int Line, string Status, string Detail);

// The result of importing a device list. Registered devices are in the fleet by the time
// this is returned, so the dashboard only has to show the summary.
public sealed record DeviceImportResponse(
    int Registered,
    int AlreadyRegistered,
    int Rejected,
    IReadOnlyList<ImportedDeviceDto> Lines);
