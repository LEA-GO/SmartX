using Microsoft.Extensions.Logging.Abstractions;
using SmartX.Api.Services;
using SmartX.Core.Commands;
using SmartX.Core.Contracts;
using SmartX.Core.Faults;
using SmartX.Core.Intelligence;
using SmartX.Core.Telemetry;

namespace SmartX.Core.Tests;

// The rules that work on a gateway with no history: a dry zone needs its valve opening,
// and anything else standing needs a person looking at it.
public sealed class FleetAdvisorTests
{
    private const string Probe = "A4:CF:12:9B:04:01";
    private const string Valve = "A4:CF:12:9B:04:02";
    private const string Meter = "A4:CF:12:9B:04:03";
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

    private static (FleetAdvisor Advisor, CommandDispatcher Commands) Build(DeviceRegistry registry)
    {
        var commands = new CommandDispatcher(
            registry, new SuggestionService(), NullLogger<CommandDispatcher>.Instance);

        return (new FleetAdvisor(registry, commands), commands);
    }

    // Feeds a settled baseline and then one reading, so the advisor sees a real value
    // and z-score rather than an unused node.
    private static void Reading(DeviceRegistry registry, string mac, double value)
    {
        for (int i = 0; i < 20; i++)
        {
            registry.Ingest(
                new TelemetryIngestRequest(mac, SensorCategory.Environmental, 50d + (i % 2), null),
                T0.AddSeconds(i));
        }

        registry.Ingest(
            new TelemetryIngestRequest(mac, SensorCategory.Environmental, value, null),
            T0.AddSeconds(30));
    }

    private static FaultDto Fault(string mac, FaultKind kind) =>
        new(mac, $"NODE-{mac[^2..]}", kind, $"{kind} on {mac}.", T0);

    // The example from the specification: a bed below its normal moisture needs the valve that
    // waters that zone, and the operator should not have to go and find it.
    [Fact]
    public void DryBedRecommendsOpeningTheValveInThatZone()
    {
        DeviceRegistry registry = Registry(
            (Probe, SensorCategory.Environmental, Greenhouse),
            (Valve, SensorCategory.Actuator, Greenhouse));

        (FleetAdvisor advisor, _) = Build(registry);

        Suggestion suggestion = advisor.Recommend([Fault(Probe, FaultKind.Critical)], 3)[0];

        Assert.Equal(SuggestionKind.RunCommand, suggestion.Kind);
        Assert.Equal(SuggestionSource.Rule, suggestion.Source);
        Assert.Equal(CommandKind.OpenValve, suggestion.Command);
        Assert.Equal(Valve, suggestion.TargetMac);
        Assert.Equal(ActionToken.ForFault("Critical", Probe), suggestion.TriggerToken);
    }

    [Fact]
    public void AValveInAnotherZoneIsNotRecommended()
    {
        DeviceRegistry registry = Registry(
            (Probe, SensorCategory.Environmental, Greenhouse),
            (Valve, SensorCategory.Actuator, PumpRoom));

        (FleetAdvisor advisor, _) = Build(registry);

        Suggestion suggestion = advisor.Recommend([Fault(Probe, FaultKind.Critical)], 3)[0];

        Assert.Equal(SuggestionKind.Investigate, suggestion.Kind);
        Assert.Equal(Probe, suggestion.TargetMac);
    }

    // Recommending a valve that is already being held open is noise.
    [Fact]
    public void AValveAlreadyHeldOpenIsNotRecommendedAgain()
    {
        DeviceRegistry registry = Registry(
            (Probe, SensorCategory.Environmental, Greenhouse),
            (Valve, SensorCategory.Actuator, Greenhouse));

        (FleetAdvisor advisor, CommandDispatcher commands) = Build(registry);

        commands.Issue(new IssueCommandRequest(Valve, null, CommandKind.OpenValve, null), "operator", T0);

        Suggestion suggestion = advisor.Recommend([Fault(Probe, FaultKind.Critical)], 3)[0];

        Assert.Equal(SuggestionKind.Investigate, suggestion.Kind);
    }

    [Fact]
    public void AnOfflineProbeIsInvestigatedRatherThanWatered()
    {
        DeviceRegistry registry = Registry(
            (Probe, SensorCategory.Environmental, Greenhouse),
            (Valve, SensorCategory.Actuator, Greenhouse));

        (FleetAdvisor advisor, _) = Build(registry);

        Suggestion suggestion = advisor.Recommend([Fault(Probe, FaultKind.Disconnected)], 3)[0];

        Assert.Equal(SuggestionKind.Investigate, suggestion.Kind);
        Assert.Equal(Probe, suggestion.TargetMac);
    }

    [Fact]
    public void AFaultyMeterIsInvestigated()
    {
        DeviceRegistry registry = Registry((Meter, SensorCategory.PowerConsumption, PumpRoom));
        (FleetAdvisor advisor, _) = Build(registry);

        Suggestion suggestion = advisor.Recommend([Fault(Meter, FaultKind.Critical)], 3)[0];

        Assert.Equal(SuggestionKind.Investigate, suggestion.Kind);
        Assert.Equal(Meter, suggestion.TargetMac);
    }

    [Fact]
    public void CriticalFaultsAreRecommendedBeforeDriftingOnes()
    {
        DeviceRegistry registry = Registry(
            (Probe, SensorCategory.Environmental, Greenhouse),
            (Meter, SensorCategory.PowerConsumption, PumpRoom));

        (FleetAdvisor advisor, _) = Build(registry);

        IReadOnlyList<Suggestion> suggestions = advisor.Recommend(
            [Fault(Probe, FaultKind.OutOfRange), Fault(Meter, FaultKind.Critical)], 3);

        Assert.Equal(Meter, suggestions[0].TargetMac);
    }

    [Fact]
    public void NothingStandingMeansNothingRecommended()
    {
        DeviceRegistry registry = Registry((Probe, SensorCategory.Environmental, Greenhouse));
        (FleetAdvisor advisor, _) = Build(registry);

        Assert.Empty(advisor.Recommend([], 3));
    }

    [Fact]
    public void FaultsForDevicesThatAreGoneAreSkipped()
    {
        DeviceRegistry registry = Registry((Probe, SensorCategory.Environmental, Greenhouse));
        (FleetAdvisor advisor, _) = Build(registry);

        Assert.Empty(advisor.Recommend([Fault(Meter, FaultKind.Critical)], 3));
    }

    [Fact]
    public void RecommendationsStopAtTheRequestedCount()
    {
        DeviceRegistry registry = Registry(
            (Probe, SensorCategory.Environmental, Greenhouse),
            (Meter, SensorCategory.PowerConsumption, PumpRoom));

        (FleetAdvisor advisor, _) = Build(registry);

        Assert.Single(advisor.Recommend(
            [Fault(Probe, FaultKind.Critical), Fault(Meter, FaultKind.Critical)], 1));
    }

    // The simulator pushes moisture faults in both directions. Opening the valve on a bed
    // that is already too wet would make it worse, so only a dry one gets watered.
    [Fact]
    public void AWetBedIsNotWatered()
    {
        DeviceRegistry registry = Registry(
            (Probe, SensorCategory.Environmental, Greenhouse),
            (Valve, SensorCategory.Actuator, Greenhouse));

        Reading(registry, Probe, 95d);

        (FleetAdvisor advisor, _) = Build(registry);

        IReadOnlyList<Suggestion> given = advisor.Recommend([Fault(Probe, FaultKind.OutOfRange)], 3);

        Suggestion only = Assert.Single(given);
        Assert.Equal(SuggestionKind.Investigate, only.Kind);
        Assert.Null(only.Command);
    }

    [Fact]
    public void ADryBedIsStillWatered()
    {
        DeviceRegistry registry = Registry(
            (Probe, SensorCategory.Environmental, Greenhouse),
            (Valve, SensorCategory.Actuator, Greenhouse));

        Reading(registry, Probe, 8d);

        (FleetAdvisor advisor, _) = Build(registry);

        IReadOnlyList<Suggestion> given = advisor.Recommend([Fault(Probe, FaultKind.Critical)], 3);

        Assert.Equal(CommandKind.OpenValve, given[0].Command);
        Assert.Equal(Valve, given[0].TargetMac);
    }
}
