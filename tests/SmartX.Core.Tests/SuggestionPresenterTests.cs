using SmartX.Api.Services;
using SmartX.Core.Analytics;
using SmartX.Core.Commands;
using SmartX.Core.Contracts;
using SmartX.Core.Faults;
using SmartX.Core.Intelligence;
using SmartX.Core.Telemetry;

namespace SmartX.Core.Tests;

// The wording an operator actually reads. The engine works in MAC addresses, so this is
// where node labels go back in.
public sealed class SuggestionPresenterTests
{
    private const string Probe = "A4:CF:12:9B:04:01";
    private const string Valve = "A4:CF:12:9B:04:02";

    private static readonly DateTimeOffset T0 = new(2026, 10, 14, 9, 0, 0, TimeSpan.Zero);

    private static Dictionary<string, DeviceLiveState> Devices() => new(StringComparer.OrdinalIgnoreCase)
    {
        [Probe] = new DeviceLiveState(
            Probe, "SOIL-05", "Greenhouse 1", "Farm / Greenhouse 1",
            SensorCategory.Environmental, NodeHealth.Anomalous, 12.4d, -4.2d, T0),
        [Valve] = new DeviceLiveState(
            Valve, "VALVE-03", "Greenhouse 1", "Farm / Greenhouse 1",
            SensorCategory.Actuator, NodeHealth.Healthy, 0d, 0d, T0),
    };

    private static Dictionary<string, FaultDto> Faults(FaultKind kind = FaultKind.Critical) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            [Probe] = new FaultDto(Probe, "SOIL-05", kind, "SOIL-05 is 4.2 sigma from its normal range.", T0),
        };

    [Fact]
    public void ARuleRecommendationNamesTheValveAndSaysWhy()
    {
        var suggestion = new Suggestion(
            SuggestionKind.RunCommand,
            SuggestionSource.Rule,
            CommandKind.OpenValve,
            Valve,
            SearchTerm: null,
            ActionToken.ForFault("Critical", Probe),
            Confidence: 0d,
            Observations: 0);

        SuggestionDto dto = SuggestionPresenter.Describe(suggestion, Devices(), Faults());

        Assert.Equal("Open the valve on VALVE-03", dto.Title);
        Assert.Equal("SOIL-05 is critical and this valve waters Greenhouse 1.", dto.Reason);
        Assert.True(dto.IsActionable);
        Assert.False(dto.HasConfidence);
        Assert.Equal("Rule", dto.Source);
    }

    [Fact]
    public void ALearnedSuggestionSaysHowOftenItFollowed()
    {
        var suggestion = new Suggestion(
            SuggestionKind.RunCommand,
            SuggestionSource.Learned,
            CommandKind.OpenValve,
            Valve,
            SearchTerm: null,
            ActionToken.ForFault("Critical", Probe),
            Confidence: 0.8d,
            Observations: 4);

        SuggestionDto dto = SuggestionPresenter.Describe(suggestion, Devices(), Faults());

        Assert.Equal("Open the valve on VALVE-03", dto.Title);
        Assert.Equal("Issued 4 times after SOIL-05 went critical.", dto.Reason);
        Assert.True(dto.HasConfidence);
    }

    // The dashboard was reading "went outofrange" before this.
    [Fact]
    public void OutOfRangeIsWrittenAsWords()
    {
        var suggestion = new Suggestion(
            SuggestionKind.Investigate,
            SuggestionSource.Learned,
            Command: null,
            Probe,
            SearchTerm: null,
            ActionToken.ForFault("OutOfRange", Valve),
            Confidence: 0.5d,
            Observations: 2);

        SuggestionDto dto = SuggestionPresenter.Describe(suggestion, Devices(), Faults());

        Assert.Equal("Check SOIL-05", dto.Title);
        Assert.Contains("VALVE-03 went out of range", dto.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("outofrange", dto.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnInvestigationRuleUsesTheFaultsOwnMessage()
    {
        var suggestion = new Suggestion(
            SuggestionKind.Investigate,
            SuggestionSource.Rule,
            Command: null,
            Probe,
            SearchTerm: null,
            ActionToken.ForFault("Critical", Probe),
            Confidence: 0d,
            Observations: 0);

        SuggestionDto dto = SuggestionPresenter.Describe(suggestion, Devices(), Faults());

        Assert.Equal("Check SOIL-05", dto.Title);
        Assert.Equal("SOIL-05 is 4.2 sigma from its normal range.", dto.Reason);
        Assert.False(dto.IsActionable);
    }

    [Fact]
    public void ASearchSuggestionQuotesTheTerm()
    {
        var suggestion = new Suggestion(
            SuggestionKind.Search,
            SuggestionSource.Learned,
            Command: null,
            TargetMac: null,
            "pump a",
            ActionToken.ForFault("Disconnected", Probe),
            Confidence: 0.6d,
            Observations: 3);

        SuggestionDto dto = SuggestionPresenter.Describe(suggestion, Devices(), Faults());

        Assert.Equal("Search \"pump a\"", dto.Title);
        Assert.Equal("Searched 3 times after SOIL-05 went offline.", dto.Reason);
    }

    // A node that has since been removed still has to render as something.
    [Fact]
    public void AnUnknownDeviceFallsBackToItsAddress()
    {
        var suggestion = new Suggestion(
            SuggestionKind.Investigate,
            SuggestionSource.Learned,
            Command: null,
            "A4:CF:12:9B:04:FF",
            SearchTerm: null,
            TriggerToken: null,
            Confidence: 0.5d,
            Observations: 2);

        SuggestionDto dto = SuggestionPresenter.Describe(suggestion, Devices(), Faults());

        Assert.Equal("Check A4:CF:12:9B:04:FF", dto.Title);
    }
}
