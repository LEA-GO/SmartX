using SmartX.Core.Contracts;
using SmartX.Core.Intelligence;

namespace SmartX.Api.Services;

// Builds everything the command stream page shows. The page loads over HTTP and is updated
// over SignalR afterwards, and both go through here so there is only one version of "what
// the dashboard shows".
public sealed class CommandStreamView
{
    private readonly CommandDispatcher _commands;
    private readonly FaultTracker _faults;
    private readonly SuggestionService _suggestions;
    private readonly FleetAdvisor _advisor;
    private readonly DeviceRegistry _registry;
    private readonly TelemetryIntake _intake;

    public CommandStreamView(
        CommandDispatcher commands,
        FaultTracker faults,
        SuggestionService suggestions,
        FleetAdvisor advisor,
        DeviceRegistry registry,
        TelemetryIntake intake)
    {
        _commands = commands;
        _faults = faults;
        _suggestions = suggestions;
        _advisor = advisor;
        _registry = registry;
        _intake = intake;
    }

    public CommandStreamSnapshot Build(DateTimeOffset nowUtc, int commands = 25)
    {
        IReadOnlyList<FaultDto> faults = _faults.Snapshot();

        IReadOnlyList<Suggestion> learned = _suggestions.Learned(
            _faults.ActiveTokens(),
            _commands.SuppressedTokens(),
            nowUtc);

        IReadOnlyList<Suggestion> rules = _advisor.Recommend(faults, SuggestionService.PanelSize);

        return new CommandStreamSnapshot(
            _commands.RecentCommands(commands),
            _commands.Stack(),
            _intake.Metrics,
            faults,
            _faults.SuppressedDuplicates,
            Present(learned, rules, faults),
            _suggestions.Stats(),
            nowUtc);
    }

    private List<SuggestionDto> Present(
        IReadOnlyList<Suggestion> learned,
        IReadOnlyList<Suggestion> rules,
        IReadOnlyList<FaultDto> faults)
    {
        var devices = new Dictionary<string, DeviceLiveState>(StringComparer.OrdinalIgnoreCase);

        foreach (DeviceLiveState device in _registry.LiveStates())
        {
            devices[device.MacAddress] = device;
        }

        var faultsByAddress = new Dictionary<string, FaultDto>(StringComparer.OrdinalIgnoreCase);

        foreach (FaultDto fault in faults)
        {
            faultsByAddress.TryAdd(fault.MacAddress, fault);
        }

        List<Suggestion> chosen = Choose(learned, rules, SuggestionService.PanelSize);
        var panel = new List<SuggestionDto>(chosen.Count);

        foreach (Suggestion suggestion in chosen)
        {
            panel.Add(SuggestionPresenter.Describe(suggestion, devices, faultsByAddress));
        }

        return panel;
    }

    // Picks the suggestions the panel has room for: ones that can be applied first, and
    // learned before rules. The last place goes to a learned suggestion if there is one,
    // otherwise a few standing faults would fill the panel with rules.
    public static List<Suggestion> Choose(
        IReadOnlyList<Suggestion> learned,
        IReadOnlyList<Suggestion> rules,
        int panelSize)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var chosen = new List<Suggestion>(panelSize);

        void Take(IEnumerable<Suggestion> candidates, int limit)
        {
            foreach (Suggestion suggestion in candidates)
            {
                if (chosen.Count >= limit)
                {
                    return;
                }

                if (seen.Add(suggestion.DedupeKey))
                {
                    chosen.Add(suggestion);
                }
            }
        }

        List<Suggestion> ordered =
            [.. learned.Concat(rules).OrderBy(s => s.Kind == SuggestionKind.RunCommand ? 0 : 1)];

        Take(ordered, learned.Count > 0 ? panelSize - 1 : panelSize);
        Take(learned, panelSize);
        Take(ordered, panelSize);

        return chosen;
    }
}
