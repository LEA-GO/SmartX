using SmartX.Core.Analytics;
using SmartX.Core.Commands;
using SmartX.Core.Contracts;
using SmartX.Core.Faults;
using SmartX.Core.Intelligence;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Services;

// Suggestions based on how the equipment works rather than on history, so a new gateway still
// has something to offer: a dry zone needs its valve opened and an unreachable node needs a look.
public sealed class FleetAdvisor
{
    private readonly DeviceRegistry _registry;
    private readonly CommandDispatcher _commands;

    public FleetAdvisor(DeviceRegistry registry, CommandDispatcher commands)
    {
        _registry = registry;
        _commands = commands;
    }

    public IReadOnlyList<Suggestion> Recommend(IReadOnlyList<FaultDto> faults, int take)
    {
        ArgumentNullException.ThrowIfNull(faults);

        if (faults.Count == 0 || take <= 0)
        {
            return [];
        }

        IReadOnlyList<DeviceLiveState> devices = _registry.LiveStates();
        var byAddress = new Dictionary<string, DeviceLiveState>(StringComparer.OrdinalIgnoreCase);

        foreach (DeviceLiveState device in devices)
        {
            byAddress[device.MacAddress] = device;
        }

        var recommendations = new List<Suggestion>();

        // Worst first, so a critical reading is recommended before a drifting one.
        foreach (FaultDto fault in faults.OrderBy(f => Rank(f.Kind)))
        {
            if (recommendations.Count >= take)
            {
                break;
            }

            if (!byAddress.TryGetValue(fault.MacAddress, out DeviceLiveState device))
            {
                continue;
            }

            string trigger = ActionToken.ForFault(fault.Kind.ToString(), fault.MacAddress);

            if (device.Category == SensorCategory.Environmental
                && fault.Kind != FaultKind.Disconnected
                && IsDry(device)
                && WateringValveFor(devices, device.Zone) is { } valve)
            {
                recommendations.Add(new Suggestion(
                    SuggestionKind.RunCommand,
                    SuggestionSource.Rule,
                    CommandKind.OpenValve,
                    valve.MacAddress,
                    SearchTerm: null,
                    trigger,
                    Confidence: 0d,
                    Observations: 0));

                continue;
            }

            recommendations.Add(new Suggestion(
                SuggestionKind.Investigate,
                SuggestionSource.Rule,
                Command: null,
                fault.MacAddress,
                SearchTerm: null,
                trigger,
                Confidence: 0d,
                Observations: 0));
        }

        return recommendations;
    }

    // Watering a bed that is already too wet makes it worse, and the simulator faults in
    // both directions. A probe counts as dry if it is under the hydroponics floor or simply
    // reading below its own baseline.
    private static bool IsDry(DeviceLiveState device) =>
        device.LastValue <= TelemetryIntake.CriticalMoisturePercent || device.ZScore < 0d;

    // The valve that waters a zone, unless an operator is already holding it open - in
    // which case recommending it again would be noise.
    private DeviceLiveState? WateringValveFor(IReadOnlyList<DeviceLiveState> devices, string zone)
    {
        foreach (DeviceLiveState device in devices)
        {
            if (device.Category != SensorCategory.Actuator
                || !string.Equals(device.Zone, zone, StringComparison.OrdinalIgnoreCase)
                || device.Health == NodeHealth.Disconnected)
            {
                continue;
            }

            if (!MacAddress.TryParse(device.MacAddress, out MacAddress address))
            {
                continue;
            }

            if (_commands.OverrideFor(address).ValveOpen != true)
            {
                return device;
            }
        }

        return null;
    }

    private static int Rank(FaultKind kind) => kind switch
    {
        FaultKind.Critical => 0,
        FaultKind.Disconnected => 1,
        _ => 2,
    };
}
