using SmartX.Core.Analytics;
using SmartX.Core.Commands;
using SmartX.Core.Faults;
using SmartX.Core.Intelligence;
using SmartX.Core.Realtime;
using SmartX.Core.Telemetry;

namespace SmartX.Core.Contracts;

// A manual override as the dashboard sends it. MacAddress names the single device to act on,
// or Zone is set instead to act on every valve in one zone.
public sealed record IssueCommandRequest(
    string? MacAddress,
    string? Zone,
    CommandKind Kind,
    string? Note);

// The override currently held over a device.
public sealed record DeviceOverrideDto(bool? ValveOpen, bool AlertsMuted, string Description)
{
    public static DeviceOverrideDto From(DeviceOverride state) =>
        new(state.ValveOpen, state.AlertsMuted, state.ToString());

    public bool IsActive => ValveOpen is not null || AlertsMuted;
}

// One line in the command stream.
public sealed record CommandLogEntryDto(
    Guid Id,
    CommandKind Kind,
    string KindName,
    string Target,
    CommandOrigin Origin,
    string IssuedBy,
    DateTimeOffset IssuedUtc,
    int AffectedDevices,
    string Summary);

// What undo and redo can currently do, so the buttons can describe themselves.
public sealed record CommandStackDto(
    int UndoDepth,
    int RedoDepth,
    string? NextUndoSummary,
    string? NextRedoSummary);

// The result of asking the gateway to run a command.
public sealed record CommandResultDto(
    bool Accepted,
    string Summary,
    int AffectedDevices,
    Guid? CommandId,
    CommandStackDto Stack,
    string? Error);

// A node as the command stream lists it.
public sealed record DeviceSummaryDto(
    string MacAddress,
    string NodeLabel,
    string Zone,
    string Placement,
    SensorCategory Category,
    string CategoryName,
    string Unit,
    NodeHealth Health,
    double LastValue,
    double ZScore,
    DateTimeOffset? LastSeenUtc,
    DeviceOverrideDto Override,
    bool AcceptsCommands);

// The result of a device search. TotalMatched is how many nodes matched before the page
// limit, so the dashboard can say "showing 20 of 48".
public sealed record DeviceSearchResponse(
    IReadOnlyList<DeviceSummaryDto> Devices,
    int TotalMatched,
    int TotalDevices,
    string? Query);

// A fault standing against one node.
public sealed record FaultDto(
    string MacAddress,
    string NodeLabel,
    FaultKind Kind,
    string Message,
    DateTimeOffset RaisedUtc);

// A recommendation as the dashboard shows it. Source is "Learned" when it came from the
// pattern engine and "Rule" when it came from a fixed rule about the equipment.
public sealed record SuggestionDto(
    string Title,
    string Reason,
    double Confidence,
    int Observations,
    string? MacAddress,
    CommandKind? Kind,
    string Source)
{
    public bool IsActionable => Kind is not null && MacAddress is not null;

    // Rules have no confidence to report: they are not counted from anything.
    public bool HasConfidence => Confidence > 0d;
}

// One reading on a timeline.
public sealed record TelemetryPointDto(DateTimeOffset TimestampUtc, double Value, NodeHealth Health);

// What happened when a critical reading was pushed through the intake on demand. QueuedAhead
// counts the routine packets already waiting when it arrived, which the priority queue let
// it overtake.
public sealed record SimulatedAlertResult(
    string MacAddress,
    string NodeLabel,
    double Value,
    StreamPriority Priority,
    int QueuedAhead,
    string Explanation);

// A node's stored readings over a time range.
public sealed record DeviceHistoryResponse(
    string MacAddress,
    string NodeLabel,
    string Unit,
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    int StoredPoints,
    IReadOnlyList<TelemetryPointDto> Points);

// Everything the command stream page shows, in one record.
//
// The same shape is returned by the HTTP endpoint the page loads with and pushed over SignalR
// afterwards, so the page has exactly one way to apply an update.
public sealed record CommandStreamSnapshot(
    IReadOnlyList<CommandLogEntryDto> RecentCommands,
    CommandStackDto Stack,
    StreamIntakeMetrics Intake,
    IReadOnlyList<FaultDto> Faults,
    long SuppressedDuplicateAlerts,
    IReadOnlyList<SuggestionDto> Suggestions,
    SuggestionEngineStats Engine,
    DateTimeOffset ServerTimeUtc);
