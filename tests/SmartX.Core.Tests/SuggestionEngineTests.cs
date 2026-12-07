using SmartX.Core.Commands;
using SmartX.Core.Intelligence;

namespace SmartX.Core.Tests;

// The engine behind "Suggested actions": it learns which action tends to follow which, and
// offers the follower when the trigger happens again.
public sealed class SuggestionEngineTests
{
    private const string Probe = "A4:CF:12:9B:04:03";
    private const string Valve = "A4:CF:12:9B:04:09";

    private static readonly DateTimeOffset T0 = new(2026, 10, 14, 9, 0, 0, TimeSpan.Zero);

    private static readonly string MoistureCritical = ActionToken.ForFault("Critical", Probe);
    private static readonly string OpenTheValve = ActionToken.ForCommand(CommandKind.OpenValve, Valve);

    private static OperatorAction Fault(DateTimeOffset at) =>
        new(ActionKind.Fault, MoistureCritical, Probe, at);

    private static OperatorAction OpenValve(DateTimeOffset at) =>
        new(ActionKind.Command, OpenTheValve, Valve, at);

    private static SuggestionContext Context(DateTimeOffset at, params string[] activeFaults) =>
        new(activeFaults, [], at);

    private static List<OperatorAction> TwoWaterings() =>
    [
        Fault(T0),
        OpenValve(T0.AddSeconds(20)),
        Fault(T0.AddMinutes(10)),
        OpenValve(T0.AddMinutes(10).AddSeconds(15)),
    ];

    // The scenario from the specification: the operator opens a valve whenever a moisture node goes
    // critical, so the engine offers it the next time that node goes critical.
    [Fact]
    public void LearnsWhichCommandFollowsAFault()
    {
        var engine = new SuggestionEngine();
        engine.Train(TwoWaterings());

        Suggestion top = engine.Suggest(Context(T0.AddMinutes(20), MoistureCritical))[0];

        Assert.Equal(SuggestionKind.RunCommand, top.Kind);
        Assert.Equal(SuggestionSource.Learned, top.Source);
        Assert.Equal(new SuggestedAction(CommandKind.OpenValve, Valve), top.Action);
        Assert.Equal(1d, top.Confidence);
        Assert.Equal(2, top.Observations);
        Assert.Equal(MoistureCritical, top.TriggerToken);
    }

    // One coincidence is not a pattern.
    [Fact]
    public void SinglePairingIsNotSuggested()
    {
        var engine = new SuggestionEngine();
        engine.Train([Fault(T0), OpenValve(T0.AddSeconds(20))]);

        Assert.Empty(engine.Suggest(Context(T0.AddMinutes(1), MoistureCritical)));
    }

    // Two actions an hour apart are not related, and treating them as related is how a
    // suggestion engine starts producing nonsense.
    [Fact]
    public void ActionsOutsideTheCorrelationWindowAreNotLinked()
    {
        var engine = new SuggestionEngine();

        engine.Train(
        [
            Fault(T0),
            OpenValve(T0 + SuggestionEngine.CorrelationWindow + TimeSpan.FromMinutes(1)),
            Fault(T0.AddHours(1)),
            OpenValve(T0.AddHours(2)),
        ]);

        Assert.Empty(engine.Suggest(Context(T0.AddHours(3), MoistureCritical)));
    }

    // An override already in force is not worth suggesting again.
    [Fact]
    public void SuppressedActionsAreNotOffered()
    {
        var engine = new SuggestionEngine();
        engine.Train(TwoWaterings());

        var context = new SuggestionContext([MoistureCritical], [OpenTheValve], T0.AddMinutes(20));

        Assert.Empty(engine.Suggest(context));
    }

    [Fact]
    public void SuggestionsAreLimitedToTheRequestedCount()
    {
        var engine = new SuggestionEngine();
        var history = new List<OperatorAction>();

        foreach (int round in new[] { 0, 1 })
        {
            foreach (CommandKind kind in new[] { CommandKind.OpenValve, CommandKind.CloseValve, CommandKind.MuteAlerts })
            {
                DateTimeOffset at = T0.AddMinutes((round * 30) + ((int)kind * 5));

                history.Add(new OperatorAction(ActionKind.Fault, MoistureCritical, Probe, at));
                history.Add(new OperatorAction(
                    ActionKind.Command, ActionToken.ForCommand(kind, Valve), Valve, at.AddSeconds(10)));
            }
        }

        engine.Train(history);

        Assert.Equal(2, engine.Suggest(Context(T0.AddHours(2), MoistureCritical), take: 2).Count);
    }

    [Fact]
    public void SuggestionsAreOrderedByStrength()
    {
        var engine = new SuggestionEngine();
        var history = new List<OperatorAction>();
        string close = ActionToken.ForCommand(CommandKind.CloseValve, Valve);

        // Opening follows the fault four times, closing only twice.
        for (int i = 0; i < 4; i++)
        {
            DateTimeOffset at = T0.AddMinutes(i * 10);
            history.Add(new OperatorAction(ActionKind.Fault, MoistureCritical, Probe, at));
            history.Add(new OperatorAction(ActionKind.Command, OpenTheValve, Valve, at.AddSeconds(10)));
        }

        for (int i = 0; i < 2; i++)
        {
            DateTimeOffset at = T0.AddHours(1).AddMinutes(i * 10);
            history.Add(new OperatorAction(ActionKind.Fault, MoistureCritical, Probe, at));
            history.Add(new OperatorAction(ActionKind.Command, close, Valve, at.AddSeconds(10)));
        }

        engine.Train(history);

        IReadOnlyList<Suggestion> suggestions = engine.Suggest(Context(T0.AddHours(3), MoistureCritical));

        Assert.Equal(CommandKind.OpenValve, suggestions[0].Command);
        Assert.True(suggestions[0].Confidence > suggestions[1].Confidence);
    }

    [Fact]
    public void SearchesAreLearnedToo()
    {
        var engine = new SuggestionEngine();
        string search = ActionToken.ForSearch("Pump A");

        for (int i = 0; i < 2; i++)
        {
            DateTimeOffset at = T0.AddMinutes(i * 10);
            engine.Observe(new OperatorAction(ActionKind.Fault, MoistureCritical, Probe, at));
            engine.Observe(new OperatorAction(ActionKind.Search, search, null, at.AddSeconds(5)));
        }

        Suggestion top = engine.Suggest(Context(T0.AddMinutes(30), MoistureCritical))[0];

        Assert.Equal(SuggestionKind.Search, top.Kind);
        Assert.Equal("pump a", top.SearchTerm);
        Assert.Null(top.Action);
    }

    [Theory]
    [InlineData("Pump A", "pump a")]
    [InlineData("  MOISTURE  ", "moisture")]
    public void SearchTermsAreFoldedSoOnePatternIsNotCountedAsSeveral(string typed, string expected) =>
        Assert.Equal($"search|{expected}", ActionToken.ForSearch(typed));

    [Fact]
    public void CommandTokensRoundTrip()
    {
        string token = ActionToken.ForCommand(CommandKind.ShutDownZone, Valve);

        Assert.True(ActionToken.TryReadCommand(token, out CommandKind kind, out string mac));
        Assert.Equal(CommandKind.ShutDownZone, kind);
        Assert.Equal(Valve, mac);
    }

    [Theory]
    [InlineData("search|pump a")]
    [InlineData("fault|Critical|A4:CF:12:9B:04:03")]
    [InlineData("nonsense")]
    public void NonCommandTokensAreNotReadAsCommands(string token) =>
        Assert.False(ActionToken.TryReadCommand(token, out _, out _));

    [Fact]
    public void StatsReportWhatTheEngineHasLearned()
    {
        var engine = new SuggestionEngine();
        engine.Train(TwoWaterings());

        engine.Suggest(Context(T0.AddMinutes(20), MoistureCritical));
        engine.MarkApplied();

        SuggestionEngineStats stats = engine.Stats();

        Assert.Equal(4, stats.ObservedActions);

        // Only the fault leads anywhere: the ten minutes between opening the valve and the
        // next fault is well outside the correlation window.
        Assert.Equal(1, stats.DistinctTriggers);
        Assert.Equal(1, stats.LearnedTransitions);
        Assert.Equal(1, stats.SuggestionsServed);
        Assert.Equal(1, stats.SuggestionsApplied);
    }

    [Fact]
    public void ResetForgetsEverythingLearned()
    {
        var engine = new SuggestionEngine();
        engine.Train(TwoWaterings());

        engine.Reset();

        Assert.Empty(engine.Suggest(Context(T0.AddMinutes(20), MoistureCritical)));
    }

    // Two routes to the same command are the same suggestion, so the panel does not show it
    // twice.
    [Fact]
    public void SuggestionsForTheSameCommandShareADedupeKey()
    {
        var learned = new Suggestion(
            SuggestionKind.RunCommand, SuggestionSource.Learned, CommandKind.OpenValve, Valve, null, null, 0.8d, 4);

        var rule = new Suggestion(
            SuggestionKind.RunCommand, SuggestionSource.Rule, CommandKind.OpenValve, Valve, null, null, 0d, 0);

        Assert.Equal(learned.DedupeKey, rule.DedupeKey);
    }

    // Two simulator faults landing near each other are a coincidence, not a habit. Learning
    // from them filled the panel with suggestions nobody had ever acted on.
    [Fact]
    public void OneFaultFollowingAnotherIsNotLearned()
    {
        var engine = new SuggestionEngine();
        string otherFault = ActionToken.ForFault("OutOfRange", Valve);

        for (int i = 0; i < 6; i++)
        {
            DateTimeOffset at = T0.AddMinutes(i * 10);

            engine.Observe(new OperatorAction(ActionKind.Fault, MoistureCritical, Probe, at));
            engine.Observe(new OperatorAction(ActionKind.Fault, otherFault, Valve, at.AddSeconds(20)));
        }

        IReadOnlyList<Suggestion> given = engine.Suggest(Context(T0.AddHours(1), MoistureCritical), 3);

        Assert.Empty(given);
        Assert.Equal(0, engine.Stats().LearnedTransitions);
    }

    // A fault is still a useful trigger - it is the follow-up that has to be the operator.
    [Fact]
    public void ACommandAfterAFaultIsStillLearned()
    {
        var engine = new SuggestionEngine();
        engine.Train(TwoWaterings());

        IReadOnlyList<Suggestion> given = engine.Suggest(Context(T0.AddMinutes(20), MoistureCritical), 3);

        Assert.Equal(CommandKind.OpenValve, Assert.Single(given).Command);
    }
}
