using Microsoft.Extensions.Logging.Abstractions;
using SmartX.Api.Services;
using SmartX.Core.Commands;
using SmartX.Core.Contracts;
using SmartX.Core.Telemetry;

namespace SmartX.Core.Tests;

// The gateway end of manual overrides: what a command changes, what it leaves alone, and
// what undo puts back.
public sealed class CommandDispatcherTests
{
    private const string ValveA = "A4:CF:12:9B:04:01";
    private const string ValveB = "A4:CF:12:9B:04:02";
    private const string Probe = "A4:CF:12:9B:04:03";
    private const string Greenhouse = "Greenhouse 1";
    private const string PumpRoom = "Pump Room";

    private static readonly DateTimeOffset T0 = new(2026, 10, 14, 9, 0, 0, TimeSpan.Zero);

    private static DeviceRegistry Registry(params (string Mac, SensorCategory Category, string Zone)[] devices)
    {
        var registry = new DeviceRegistry(TimeSpan.FromSeconds(12));

        foreach ((string mac, SensorCategory category, string zone) in devices)
        {
            registry.TryRegister(
                new SensorRegistrationRequest(
                    mac, "Bloubergstrand Farm", zone, null, $"NODE-{mac[^2..]}", category, 500),
                MacAddress.Parse(mac),
                isSimulated: true,
                out _);
        }

        return registry;
    }

    private static CommandDispatcher Dispatcher(DeviceRegistry registry) =>
        new(registry, new SuggestionService(), NullLogger<CommandDispatcher>.Instance);

    private static IssueCommandRequest OnDevice(string mac, CommandKind kind) => new(mac, null, kind, null);

    private static IssueCommandRequest OnZone(string zone, CommandKind kind) => new(null, zone, kind, null);

    private static DeviceOverride Held(CommandDispatcher dispatcher, string mac) =>
        dispatcher.OverrideFor(MacAddress.Parse(mac));

    [Fact]
    public void OpeningAValveHoldsItOpen()
    {
        DeviceRegistry registry = Registry((ValveA, SensorCategory.Actuator, Greenhouse));
        CommandDispatcher dispatcher = Dispatcher(registry);

        CommandResultDto result = dispatcher.Issue(OnDevice(ValveA, CommandKind.OpenValve), "operator", T0);

        Assert.True(result.Accepted);
        Assert.Equal(1, result.AffectedDevices);
        Assert.True(Held(dispatcher, ValveA).ValveOpen);
        Assert.Equal(1, result.Stack.UndoDepth);
    }

    [Fact]
    public void ReleasingAValveGivesItBackToTheNode()
    {
        DeviceRegistry registry = Registry((ValveA, SensorCategory.Actuator, Greenhouse));
        CommandDispatcher dispatcher = Dispatcher(registry);

        dispatcher.Issue(OnDevice(ValveA, CommandKind.OpenValve), "operator", T0);
        dispatcher.Issue(OnDevice(ValveA, CommandKind.ReleaseValve), "operator", T0.AddSeconds(5));

        Assert.Null(Held(dispatcher, ValveA).ValveOpen);
    }

    [Fact]
    public void CommandForAnUnknownDeviceIsRefused()
    {
        CommandDispatcher dispatcher = Dispatcher(Registry());

        CommandResultDto result = dispatcher.Issue(OnDevice(ValveA, CommandKind.OpenValve), "operator", T0);

        Assert.False(result.Accepted);
        Assert.Contains("not registered", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CommandWithAMalformedAddressIsRefused()
    {
        CommandDispatcher dispatcher = Dispatcher(Registry());

        CommandResultDto result = dispatcher.Issue(OnDevice("not-a-mac", CommandKind.OpenValve), "operator", T0);

        Assert.False(result.Accepted);
        Assert.Equal(0, result.Stack.UndoDepth);
    }

    // A command that changes nothing must not land on the undo stack, or undo would spend a
    // press putting back something that was already there.
    [Fact]
    public void RepeatingACommandChangesNothingAndIsNotRecorded()
    {
        DeviceRegistry registry = Registry((ValveA, SensorCategory.Actuator, Greenhouse));
        CommandDispatcher dispatcher = Dispatcher(registry);

        dispatcher.Issue(OnDevice(ValveA, CommandKind.OpenValve), "operator", T0);
        CommandResultDto again = dispatcher.Issue(
            OnDevice(ValveA, CommandKind.OpenValve), "operator", T0.AddSeconds(1));

        Assert.True(again.Accepted);
        Assert.Equal(0, again.AffectedDevices);
        Assert.Equal(1, again.Stack.UndoDepth);
    }

    [Fact]
    public void ShuttingDownAZoneTouchesOnlyItsActuators()
    {
        DeviceRegistry registry = Registry(
            (ValveA, SensorCategory.Actuator, Greenhouse),
            (ValveB, SensorCategory.Actuator, PumpRoom),
            (Probe, SensorCategory.Environmental, Greenhouse));

        CommandDispatcher dispatcher = Dispatcher(registry);

        CommandResultDto result = dispatcher.Issue(OnZone(Greenhouse, CommandKind.ShutDownZone), "operator", T0);

        Assert.Equal(1, result.AffectedDevices);
        Assert.False(Held(dispatcher, ValveA).ValveOpen);
        Assert.Null(Held(dispatcher, ValveB).ValveOpen);
        Assert.Null(Held(dispatcher, Probe).ValveOpen);
    }

    [Fact]
    public void ShuttingDownAZoneWithoutNamingItIsRefused()
    {
        CommandDispatcher dispatcher = Dispatcher(Registry());

        CommandResultDto result = dispatcher.Issue(
            new IssueCommandRequest(null, null, CommandKind.ShutDownZone, null), "operator", T0);

        Assert.False(result.Accepted);
    }

    // The case the undo stack exists for: reverting an emergency stop must not open the
    // valves that were already shut before it.
    [Fact]
    public void UndoingAZoneShutdownRestoresEachValveToWhatItWas()
    {
        DeviceRegistry registry = Registry(
            (ValveA, SensorCategory.Actuator, Greenhouse),
            (ValveB, SensorCategory.Actuator, Greenhouse));

        CommandDispatcher dispatcher = Dispatcher(registry);

        // A is already being held open by hand; B is left to the node.
        dispatcher.Issue(OnDevice(ValveA, CommandKind.OpenValve), "operator", T0);
        dispatcher.Issue(OnZone(Greenhouse, CommandKind.ShutDownZone), "operator", T0.AddSeconds(10));

        Assert.False(Held(dispatcher, ValveA).ValveOpen);
        Assert.False(Held(dispatcher, ValveB).ValveOpen);

        CommandResultDto undone = dispatcher.Undo("operator", T0.AddSeconds(20));

        Assert.True(undone.Accepted);
        Assert.True(Held(dispatcher, ValveA).ValveOpen);
        Assert.Null(Held(dispatcher, ValveB).ValveOpen);
    }

    [Fact]
    public void UndoWithNothingToUndoIsRefused()
    {
        CommandDispatcher dispatcher = Dispatcher(Registry());

        CommandResultDto result = dispatcher.Undo("operator", T0);

        Assert.False(result.Accepted);
        Assert.Contains("nothing to undo", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RedoPutsAnUndoneCommandBack()
    {
        DeviceRegistry registry = Registry((ValveA, SensorCategory.Actuator, Greenhouse));
        CommandDispatcher dispatcher = Dispatcher(registry);

        dispatcher.Issue(OnDevice(ValveA, CommandKind.OpenValve), "operator", T0);
        dispatcher.Undo("operator", T0.AddSeconds(5));

        Assert.Null(Held(dispatcher, ValveA).ValveOpen);

        CommandResultDto redone = dispatcher.Redo("operator", T0.AddSeconds(10));

        Assert.True(redone.Accepted);
        Assert.True(Held(dispatcher, ValveA).ValveOpen);
    }

    // A node can be removed between issuing a command and reverting it. Writing an override
    // for a device the gateway no longer knows about would leave state nothing can clear.
    [Fact]
    public void UndoSkipsDevicesThatHaveSinceBeenRemoved()
    {
        DeviceRegistry registry = Registry((ValveA, SensorCategory.Actuator, Greenhouse));
        CommandDispatcher dispatcher = Dispatcher(registry);

        dispatcher.Issue(OnDevice(ValveA, CommandKind.OpenValve), "operator", T0);
        registry.Remove(MacAddress.Parse(ValveA));

        CommandResultDto undone = dispatcher.Undo("operator", T0.AddSeconds(30));

        Assert.True(undone.Accepted);
        Assert.Equal(0, undone.AffectedDevices);
        Assert.Contains("no longer registered", undone.Summary, StringComparison.OrdinalIgnoreCase);

        // The command still leaves the undo stack, so one dead device cannot block undo
        // for everything issued after it.
        Assert.Equal(0, undone.Stack.UndoDepth);
    }

    [Fact]
    public void UndoRestoresTheDevicesThatAreStillRegistered()
    {
        DeviceRegistry registry = Registry(
            (ValveA, SensorCategory.Actuator, Greenhouse),
            (ValveB, SensorCategory.Actuator, Greenhouse));

        CommandDispatcher dispatcher = Dispatcher(registry);

        dispatcher.Issue(OnZone(Greenhouse, CommandKind.ShutDownZone), "operator", T0);
        registry.Remove(MacAddress.Parse(ValveB));

        CommandResultDto undone = dispatcher.Undo("operator", T0.AddSeconds(30));

        Assert.Equal(1, undone.AffectedDevices);
        Assert.Null(Held(dispatcher, ValveA).ValveOpen);
        Assert.Contains("1 device no longer registered", undone.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void MutingANodeIsRecordedAsAnOverride()
    {
        DeviceRegistry registry = Registry((Probe, SensorCategory.Environmental, Greenhouse));
        CommandDispatcher dispatcher = Dispatcher(registry);

        dispatcher.Issue(OnDevice(Probe, CommandKind.MuteAlerts), "operator", T0);

        Assert.True(dispatcher.AlertsMuted(Probe));

        dispatcher.Issue(OnDevice(Probe, CommandKind.UnmuteAlerts), "operator", T0.AddSeconds(5));

        Assert.False(dispatcher.AlertsMuted(Probe));
    }

    [Fact]
    public void TheLogShowsTheNewestCommandFirstAndNamesWhoSentIt()
    {
        DeviceRegistry registry = Registry((ValveA, SensorCategory.Actuator, Greenhouse));
        CommandDispatcher dispatcher = Dispatcher(registry);

        dispatcher.Issue(OnDevice(ValveA, CommandKind.OpenValve), "first@smartx.local", T0);
        dispatcher.Issue(OnDevice(ValveA, CommandKind.CloseValve), "second@smartx.local", T0.AddSeconds(5));

        IReadOnlyList<CommandLogEntryDto> log = dispatcher.RecentCommands();

        Assert.Equal(CommandKind.CloseValve, log[0].Kind);
        Assert.Equal("second@smartx.local", log[0].IssuedBy);
        Assert.Equal(CommandKind.OpenValve, log[1].Kind);
    }

    // An undo is part of the history, not a gap in it.
    [Fact]
    public void AnUndoAppearsInTheLog()
    {
        DeviceRegistry registry = Registry((ValveA, SensorCategory.Actuator, Greenhouse));
        CommandDispatcher dispatcher = Dispatcher(registry);

        dispatcher.Issue(OnDevice(ValveA, CommandKind.OpenValve), "operator", T0);
        dispatcher.Undo("operator", T0.AddSeconds(5));

        Assert.Equal(CommandOrigin.Undo, dispatcher.RecentCommands()[0].Origin);
    }

    [Fact]
    public void AnOverrideInForceIsSuppressedFromSuggestions()
    {
        DeviceRegistry registry = Registry((ValveA, SensorCategory.Actuator, Greenhouse));
        CommandDispatcher dispatcher = Dispatcher(registry);

        dispatcher.Issue(OnDevice(ValveA, CommandKind.OpenValve), "operator", T0);

        Assert.Contains(
            Core.Intelligence.ActionToken.ForCommand(CommandKind.OpenValve, ValveA),
            dispatcher.SuppressedTokens());
    }

    [Fact]
    public void OverridesAreReportedForTheDeviceList()
    {
        DeviceRegistry registry = Registry((ValveA, SensorCategory.Actuator, Greenhouse));
        CommandDispatcher dispatcher = Dispatcher(registry);

        dispatcher.Issue(OnDevice(ValveA, CommandKind.CloseValve), "operator", T0);

        Assert.True(dispatcher.Overrides().ContainsKey(ValveA));
    }

    // The log and the undo button are read by a person, who knows the node by its label.
    [Fact]
    public void ACommandIsDescribedByTheNodeLabelRatherThanItsAddress()
    {
        DeviceRegistry registry = Registry((ValveA, SensorCategory.Actuator, Greenhouse));
        CommandDispatcher dispatcher = Dispatcher(registry);

        CommandResultDto result = dispatcher.Issue(OnDevice(ValveA, CommandKind.OpenValve), "operator", T0);

        Assert.Equal("Held NODE-01 open", result.Summary);
        Assert.DoesNotContain(ValveA, result.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Held NODE-01 open", dispatcher.Stack().NextUndoSummary);
    }

    [Fact]
    public void AZoneCommandCountsTheValvesItActuallyShut()
    {
        DeviceRegistry registry = Registry(
            (ValveA, SensorCategory.Actuator, Greenhouse),
            (ValveB, SensorCategory.Actuator, Greenhouse),
            (Probe, SensorCategory.Environmental, Greenhouse));

        CommandDispatcher dispatcher = Dispatcher(registry);

        CommandResultDto result = dispatcher.Issue(OnZone(Greenhouse, CommandKind.ShutDownZone), "operator", T0);

        Assert.Equal($"Shut down 2 valves in {Greenhouse}", result.Summary);
    }

    // One of anything reads as "1 valve", never "1 valve(s)".
    [Fact]
    public void ASingleValveIsNotCountedInThePlural()
    {
        DeviceRegistry registry = Registry(
            (ValveA, SensorCategory.Actuator, Greenhouse),
            (ValveB, SensorCategory.Actuator, PumpRoom));

        CommandDispatcher dispatcher = Dispatcher(registry);

        CommandResultDto result = dispatcher.Issue(OnZone(PumpRoom, CommandKind.ShutDownZone), "operator", T0);

        Assert.Equal($"Shut down 1 valve in {PumpRoom}", result.Summary);
    }
}
