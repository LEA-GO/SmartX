using SmartX.Core.Commands;

namespace SmartX.Core.Intelligence;

// Predicts the operator's next action by counting which action followed which within the
// correlation window. Confidence is how often B followed A, and faults count as actions too.
public sealed class SuggestionEngine
{
    // Two actions further apart than this are not treated as related.
    public static readonly TimeSpan CorrelationWindow = TimeSpan.FromMinutes(3);

    public const int RecentWindow = 50;

    // One coincidence should not become advice.
    public const int MinimumObservations = 2;

    // trigger -> what followed it -> how often.
    private readonly Dictionary<string, Dictionary<string, int>> _transitions = new(StringComparer.Ordinal);

    // trigger -> how often it led anywhere, which is the denominator for confidence.
    private readonly Dictionary<string, int> _occurrences = new(StringComparer.Ordinal);

    private readonly Queue<OperatorAction> _recent = new();
    private readonly Lock _gate = new();

    private OperatorAction? _previous;
    private long _observed;
    private long _served;
    private long _applied;

    public void Observe(OperatorAction action)
    {
        lock (_gate)
        {
            _observed++;

            // Only what an operator did counts as a follow-up. A fault arriving after
            // another fault is the simulator, not a habit, and learning from it fills the
            // panel with coincidences.
            if (action.Kind != ActionKind.Fault
                && _previous is { } previous
                && action.AtUtc - previous.AtUtc <= CorrelationWindow
                && !string.Equals(previous.Token, action.Token, StringComparison.Ordinal))
            {
                if (!_transitions.TryGetValue(previous.Token, out Dictionary<string, int>? followers))
                {
                    followers = new Dictionary<string, int>(StringComparer.Ordinal);
                    _transitions[previous.Token] = followers;
                }

                followers[action.Token] = followers.GetValueOrDefault(action.Token) + 1;
                _occurrences[previous.Token] = _occurrences.GetValueOrDefault(previous.Token) + 1;
            }

            _previous = action;
            _recent.Enqueue(action);

            while (_recent.Count > RecentWindow)
            {
                _recent.Dequeue();
            }
        }
    }

    public void Train(IEnumerable<OperatorAction> history)
    {
        ArgumentNullException.ThrowIfNull(history);

        foreach (OperatorAction action in history)
        {
            Observe(action);
        }
    }

    public void MarkApplied()
    {
        lock (_gate)
        {
            _applied++;
        }
    }

    // Three things can trigger a suggestion and they carry different weight: what just
    // happened matters most, what happened before it still counts, and a fault standing
    // right now matters because nobody has dealt with it yet.
    public IReadOnlyList<Suggestion> Suggest(SuggestionContext context, int take = 3)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);

        var candidates = new Dictionary<string, Candidate>(StringComparer.Ordinal);

        lock (_gate)
        {
            OperatorAction[] recent = [.. _recent.Reverse().Take(2)];

            if (recent.Length > 0)
            {
                Collect(recent[0].Token, weight: 1.0d, candidates);
            }

            if (recent.Length > 1)
            {
                Collect(recent[1].Token, weight: 0.5d, candidates);
            }

            foreach (string faultToken in context.ActiveFaultTokens)
            {
                Collect(faultToken, weight: 0.8d, candidates);
            }

            _served++;
        }

        foreach (string suppressed in context.SuppressedTokens)
        {
            candidates.Remove(suppressed);
        }

        return RankTop(candidates.Values, take);
    }

    public SuggestionEngineStats Stats()
    {
        lock (_gate)
        {
            int transitions = 0;

            foreach (Dictionary<string, int> followers in _transitions.Values)
            {
                transitions += followers.Count;
            }

            return new SuggestionEngineStats(_observed, _transitions.Count, transitions, _served, _applied);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _transitions.Clear();
            _occurrences.Clear();
            _recent.Clear();
            _previous = null;
        }
    }

    private void Collect(string trigger, double weight, Dictionary<string, Candidate> candidates)
    {
        if (!_transitions.TryGetValue(trigger, out Dictionary<string, int>? followers)
            || !_occurrences.TryGetValue(trigger, out int total)
            || total == 0)
        {
            return;
        }

        foreach ((string token, int count) in followers)
        {
            if (count < MinimumObservations)
            {
                continue;
            }

            double confidence = count / (double)total;
            double score = confidence * weight;

            // Reached from two triggers at once means more likely, not less, so the
            // stronger route wins rather than whichever was examined last.
            if (!candidates.TryGetValue(token, out Candidate existing) || score > existing.Score)
            {
                candidates[token] = new Candidate(token, score, confidence, count, trigger);
            }
        }
    }

    // Keeping the best few in a heap of that size costs O(n log k), where sorting every
    // candidate to take three would be O(n log n).
    private static List<Suggestion> RankTop(IEnumerable<Candidate> candidates, int take)
    {
        var heap = new PriorityQueue<Candidate, double>();

        foreach (Candidate candidate in candidates)
        {
            if (heap.Count < take)
            {
                heap.Enqueue(candidate, candidate.Score);
            }
            else if (heap.TryPeek(out _, out double weakest) && candidate.Score > weakest)
            {
                heap.DequeueEnqueue(candidate, candidate.Score);
            }
        }

        var ordered = new List<Suggestion>(heap.Count);

        while (heap.TryDequeue(out Candidate candidate, out _))
        {
            ordered.Add(ToSuggestion(candidate));
        }

        // The heap gives them up weakest first; the dashboard wants the strongest first.
        ordered.Reverse();
        return ordered;
    }

    private static Suggestion ToSuggestion(Candidate candidate)
    {
        double confidence = Math.Round(candidate.Confidence, 2);

        if (ActionToken.TryReadCommand(candidate.Token, out CommandKind kind, out string mac))
        {
            return new Suggestion(
                SuggestionKind.RunCommand,
                SuggestionSource.Learned,
                kind,
                mac,
                SearchTerm: null,
                candidate.Trigger,
                confidence,
                candidate.Observations);
        }

        if (ActionToken.TryReadFault(candidate.Token, out _, out string faultMac))
        {
            return new Suggestion(
                SuggestionKind.Investigate,
                SuggestionSource.Learned,
                Command: null,
                faultMac,
                SearchTerm: null,
                candidate.Trigger,
                confidence,
                candidate.Observations);
        }

        ActionToken.TryReadSearch(candidate.Token, out string term);

        return new Suggestion(
            SuggestionKind.Search,
            SuggestionSource.Learned,
            Command: null,
            TargetMac: null,
            term,
            candidate.Trigger,
            confidence,
            candidate.Observations);
    }

    private readonly record struct Candidate(
        string Token,
        double Score,
        double Confidence,
        int Observations,
        string Trigger);
}
