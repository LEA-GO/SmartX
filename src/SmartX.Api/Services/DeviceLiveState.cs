using SmartX.Core.Analytics;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Services;

// One node's current values, copied out of the registry under its own lock. The command
// stream reads the fleet far more often than it changes it, and copying the few values that
// matter keeps each device's lock held for a field read and nothing else.
public readonly record struct DeviceLiveState(
    string MacAddress,
    string NodeLabel,
    string Zone,
    string Placement,
    SensorCategory Category,
    NodeHealth Health,
    double LastValue,
    double ZScore,
    DateTimeOffset? LastSeenUtc)
{
    // Only actuators take open and shut commands.
    public bool AcceptsCommands => Category == SensorCategory.Actuator;
}
