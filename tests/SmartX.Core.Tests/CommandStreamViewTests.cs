using SmartX.Api.Services;
using SmartX.Core.Commands;
using SmartX.Core.Intelligence;

namespace SmartX.Core.Tests;

// What the suggestion panel shows when both halves of the engine have something to say and
// there is only room for three.
public sealed class CommandStreamViewTests
{
    private const int PanelSize = 3;

    private static Suggestion Rule(string mac) => new(
        SuggestionKind.RunCommand,
        SuggestionSource.Rule,
        CommandKind.OpenValve,
        mac,
        SearchTerm: null,
        TriggerToken: null,
        Confidence: 0d,
        Observations: 0);

    private static Suggestion LearnedCheck(string mac) => new(
        SuggestionKind.Investigate,
        SuggestionSource.Learned,
        Command: null,
        mac,
        SearchTerm: null,
        TriggerToken: "fault:Critical:AA",
        Confidence: 0.5d,
        Observations: 2);

    private static Suggestion LearnedCommand(string mac) => new(
        SuggestionKind.RunCommand,
        SuggestionSource.Learned,
        CommandKind.OpenValve,
        mac,
        SearchTerm: null,
        TriggerToken: "search:pump",
        Confidence: 0.8d,
        Observations: 4);

    [Fact]
    public void ACommandComesBeforeSomethingThatOnlyPointsAtANode()
    {
        List<Suggestion> chosen = CommandStreamView.Choose(
            [LearnedCheck("AA:00:00:00:00:01")],
            [Rule("BB:00:00:00:00:01")],
            PanelSize);

        Assert.Equal(SuggestionKind.RunCommand, chosen[0].Kind);
        Assert.Equal(SuggestionKind.Investigate, chosen[1].Kind);
    }

    [Fact]
    public void WhatTheEngineLearnedComesBeforeARuleOfTheSameKind()
    {
        List<Suggestion> chosen = CommandStreamView.Choose(
            [LearnedCommand("AA:00:00:00:00:01")],
            [Rule("BB:00:00:00:00:01")],
            PanelSize);

        Assert.Equal(SuggestionSource.Learned, chosen[0].Source);
    }

    // The reason the panel reserves a place: a fleet with three standing faults produces
    // three rule recommendations, and the predictive half would never be seen.
    [Fact]
    public void RulesCannotFillThePanelAndHideWhatWasLearned()
    {
        List<Suggestion> chosen = CommandStreamView.Choose(
            [LearnedCheck("AA:00:00:00:00:01")],
            [Rule("BB:00:00:00:00:01"), Rule("BB:00:00:00:00:02"), Rule("BB:00:00:00:00:03")],
            PanelSize);

        Assert.Equal(PanelSize, chosen.Count);
        Assert.Contains(chosen, suggestion => suggestion.Source == SuggestionSource.Learned);
    }

    [Fact]
    public void ThePanelStillFillsUpWhenNothingHasBeenLearned()
    {
        List<Suggestion> chosen = CommandStreamView.Choose(
            [],
            [Rule("BB:00:00:00:00:01"), Rule("BB:00:00:00:00:02"), Rule("BB:00:00:00:00:03")],
            PanelSize);

        Assert.Equal(PanelSize, chosen.Count);
        Assert.All(chosen, suggestion => Assert.Equal(SuggestionSource.Rule, suggestion.Source));
    }

    // A rule and a learned pattern can both land on the same valve.
    [Fact]
    public void TheSameRecommendationIsNotListedTwice()
    {
        List<Suggestion> chosen = CommandStreamView.Choose(
            [LearnedCommand("AA:00:00:00:00:01")],
            [Rule("AA:00:00:00:00:01")],
            PanelSize);

        Assert.Single(chosen);
        Assert.Equal(SuggestionSource.Learned, chosen[0].Source);
    }

    [Fact]
    public void NothingToSayMeansAnEmptyPanel()
    {
        Assert.Empty(CommandStreamView.Choose([], [], PanelSize));
    }
}
