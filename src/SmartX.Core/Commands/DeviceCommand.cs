namespace SmartX.Core.Commands;

public enum CommandKind
{
    OpenValve = 0,
    CloseValve = 1,

    // Drop the override and let the device follow its own schedule again.
    ReleaseValve = 2,

    MuteAlerts = 3,
    UnmuteAlerts = 4,

    // Emergency stop: shut every valve in one zone.
    ShutDownZone = 5,
}

public enum CommandOrigin
{
    Operator = 0,
    Suggestion = 1,
    Undo = 2,
    Redo = 3,
}

public readonly record struct CommandScope(string? MacAddress, string? Zone)
{
    public static CommandScope Device(string macAddress) => new(macAddress, null);

    public static CommandScope ZoneWide(string zone) => new(null, zone);

    public bool IsZoneWide => !string.IsNullOrWhiteSpace(Zone);

    public override string ToString() =>
        IsZoneWide ? $"zone {Zone}" : MacAddress ?? "(no target)";
}

// ValveOpen is deliberately three-state: null means no override at all, which is not the
// same as "commanded shut", and undo has to be able to restore either.
public readonly record struct DeviceOverride(bool? ValveOpen, bool AlertsMuted)
{
    public static DeviceOverride None => new(null, false);

    public bool IsActive => ValveOpen is not null || AlertsMuted;

    public override string ToString() => (ValveOpen, AlertsMuted) switch
    {
        (true, true) => "held open, alerts muted",
        (true, false) => "held open",
        (false, true) => "held shut, alerts muted",
        (false, false) => "held shut",
        (null, true) => "alerts muted",
        (null, false) => "no override",
    };
}

// What a command did to one device, and what it looked like beforehand. Recording the
// previous value per device is what makes undo exact: reverting "shut down the zone" by
// opening every valve would be wrong, because the ones that were already shut must stay
// shut.
public readonly record struct DeviceEffect(string MacAddress, DeviceOverride Before, DeviceOverride After);

public sealed record CommandRecord(
    Guid Id,
    CommandKind Kind,
    CommandScope Scope,
    CommandOrigin Origin,
    string IssuedBy,
    DateTimeOffset IssuedUtc,
    IReadOnlyList<DeviceEffect> Effects,
    string Summary)
{
    // A command that changed nothing has nothing to put back.
    public bool IsReversible => Effects.Count > 0;

    public int AffectedDevices => Effects.Count;
}
