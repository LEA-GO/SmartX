using System.Globalization;
using SmartX.Core.Analytics;
using SmartX.Core.Contracts;
using SmartX.Core.Faults;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Services;

// Keeps the list of faults standing against the fleet, one entry per node and kind however
// many times it is reported. A node reading far out of range says so on every packet, four
// times a second, and raising an alert each time would bury the one fault nobody has seen
// yet.
public sealed class FaultTracker
{
    private static readonly FaultKind[] AllKinds = Enum.GetValues<FaultKind>();

    private readonly ActiveFaultSet _faults = new();
    private readonly DeviceRegistry _registry;
    private readonly SuggestionService _suggestions;
    private readonly CommandDispatcher _commands;

    public FaultTracker(
        DeviceRegistry registry,
        SuggestionService suggestions,
        CommandDispatcher commands)
    {
        _registry = registry;
        _suggestions = suggestions;
        _commands = commands;
    }

    public int Count => _faults.Count;

    public long SuppressedDuplicates => _faults.SuppressedDuplicates;

    public void Evaluate(DeviceLiveState device, DateTimeOffset nowUtc)
    {
        FaultKind? current = device.Health switch
        {
            NodeHealth.Disconnected => FaultKind.Disconnected,
            NodeHealth.Anomalous => FaultKind.Critical,
            NodeHealth.Elevated => FaultKind.OutOfRange,
            _ => null,
        };

        // A node can only be in one fault state at a time, so anything else it was in has
        // ended. Clearing a fault that was not standing is a no-op.
        foreach (FaultKind kind in AllKinds)
        {
            if (current != kind)
            {
                _faults.Clear(device.MacAddress, kind);
            }
        }

        if (current is not { } active)
        {
            return;
        }

        // An operator working on known-faulty hardware has asked not to hear about it.
        if (_commands.AlertsMuted(device.MacAddress))
        {
            _faults.Clear(device.MacAddress, active);
            return;
        }

        var entry = new FaultEntry(device.MacAddress, active, Describe(device, active), nowUtc);

        // Only a genuinely new fault teaches the engine, so a node that has been offline for
        // an hour does not drown the model in one repeated event.
        if (_faults.TryRaise(entry))
        {
            _suggestions.ObserveFault(active, device.MacAddress, nowUtc);
        }
    }

    public void EvaluateAll(IReadOnlyList<DeviceLiveState> devices, DateTimeOffset nowUtc)
    {
        foreach (DeviceLiveState device in devices)
        {
            Evaluate(device, nowUtc);
        }
    }

    // Standing faults with the node labels an operator recognises.
    public IReadOnlyList<FaultDto> Snapshot()
    {
        var faults = new List<FaultDto>();

        foreach (FaultEntry fault in _faults.Snapshot())
        {
            string label = fault.MacAddress;

            if (MacAddress.TryParse(fault.MacAddress, out MacAddress address)
                && _registry.LiveState(address) is { } device)
            {
                label = device.NodeLabel;
            }

            faults.Add(new FaultDto(fault.MacAddress, label, fault.Kind, fault.Message, fault.RaisedUtc));
        }

        return faults;
    }

    // The same faults as the suggestion engine names them.
    public IReadOnlyList<string> ActiveTokens() =>
        [.. _faults.Snapshot().Select(fault => SuggestionService.FaultToken(fault.Kind, fault.MacAddress))];

    private static string Describe(DeviceLiveState device, FaultKind kind) => kind switch
    {
        FaultKind.Disconnected => $"{device.NodeLabel} has stopped reporting.",
        FaultKind.Critical => string.Create(
            CultureInfo.InvariantCulture,
            $"{device.NodeLabel} is {Math.Abs(device.ZScore):N1} sigma from its normal range."),
        FaultKind.OutOfRange => $"{device.NodeLabel} is drifting outside its normal range.",
        _ => "Unknown fault.",
    };
}
