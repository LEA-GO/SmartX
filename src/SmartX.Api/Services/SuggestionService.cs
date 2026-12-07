using SmartX.Core.Commands;
using SmartX.Core.Faults;
using SmartX.Core.Intelligence;

namespace SmartX.Api.Services;

// Everything an operator does, and everything the fleet does to itself, is reported here.
// The engine is given no way to reach the registry: it learns from a stream of small facts
// and answers with suggestions, which keeps it testable on its own.
public sealed class SuggestionService
{
    public const int PanelSize = 3;

    private readonly SuggestionEngine _engine = new();

    public void ObserveCommand(CommandKind kind, string macAddress, DateTimeOffset atUtc) =>
        _engine.Observe(new OperatorAction(
            ActionKind.Command,
            ActionToken.ForCommand(kind, macAddress),
            macAddress,
            atUtc));

    public void ObserveSearch(string term, DateTimeOffset atUtc)
    {
        if (string.IsNullOrWhiteSpace(term))
        {
            return;
        }

        _engine.Observe(new OperatorAction(ActionKind.Search, ActionToken.ForSearch(term), null, atUtc));
    }

    public void ObserveFault(FaultKind kind, string macAddress, DateTimeOffset atUtc) =>
        _engine.Observe(new OperatorAction(
            ActionKind.Fault,
            ActionToken.ForFault(kind.ToString(), macAddress),
            macAddress,
            atUtc));

    public void Train(IEnumerable<OperatorAction> history) => _engine.Train(history);

    public void MarkApplied() => _engine.MarkApplied();

    public SuggestionEngineStats Stats() => _engine.Stats();

    public IReadOnlyList<Suggestion> Learned(
        IReadOnlyCollection<string> activeFaultTokens,
        IReadOnlyCollection<string> suppressedTokens,
        DateTimeOffset nowUtc,
        int take = PanelSize) =>
        _engine.Suggest(new SuggestionContext(activeFaultTokens, suppressedTokens, nowUtc), take);

    public static string FaultToken(FaultKind kind, string macAddress) =>
        ActionToken.ForFault(kind.ToString(), macAddress);
}
