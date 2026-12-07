using SmartX.Core.Commands;

namespace SmartX.Core.Intelligence;

public enum ActionKind
{
    Search = 0,
    Command = 1,
    Fault = 2,
}

// One thing that happened. Token is what the engine actually counts, so two actions that
// mean the same thing have to produce the same token.
public readonly record struct OperatorAction(
    ActionKind Kind,
    string Token,
    string? MacAddress,
    DateTimeOffset AtUtc);

// MAC addresses contain colons, so the fields are separated by a bar instead.
public static class ActionToken
{
    public const char Separator = '|';

    public static string ForSearch(string term) =>
        $"search{Separator}{Normalise(term)}";

    public static string ForCommand(CommandKind kind, string macAddress) =>
        $"command{Separator}{kind}{Separator}{macAddress.ToUpperInvariant()}";

    public static string ForFault(string faultKind, string macAddress) =>
        $"fault{Separator}{faultKind}{Separator}{macAddress.ToUpperInvariant()}";

    public static bool TryReadCommand(string token, out CommandKind kind, out string macAddress)
    {
        kind = default;
        macAddress = string.Empty;

        string[] parts = token.Split(Separator);

        if (parts.Length != 3
            || !string.Equals(parts[0], "command", StringComparison.Ordinal)
            || !Enum.TryParse(parts[1], out kind))
        {
            return false;
        }

        macAddress = parts[2];
        return true;
    }

    public static bool TryReadFault(string token, out string faultKind, out string macAddress)
    {
        faultKind = string.Empty;
        macAddress = string.Empty;

        string[] parts = token.Split(Separator);

        if (parts.Length != 3 || !string.Equals(parts[0], "fault", StringComparison.Ordinal))
        {
            return false;
        }

        faultKind = parts[1];
        macAddress = parts[2];
        return true;
    }

    public static bool TryReadSearch(string token, out string term)
    {
        string[] parts = token.Split(Separator);

        if (parts.Length == 2 && string.Equals(parts[0], "search", StringComparison.Ordinal))
        {
            term = parts[1];
            return true;
        }

        term = string.Empty;
        return false;
    }

    // "Pump A", "pump a" and " PUMP A " should all count as the same search.
    public static string Normalise(string term) => term.Trim().ToLowerInvariant();
}

public readonly record struct SuggestedAction(CommandKind Kind, string MacAddress);

public enum SuggestionKind
{
    RunCommand = 0,
    Investigate = 1,
    Search = 2,
}

public enum SuggestionSource
{
    // Counted from what operators actually did before.
    Learned = 0,

    // A fixed rule about the equipment, which works on a gateway with no history yet.
    Rule = 1,
}

// Just the facts. The wording is built in the API layer, which can look up node labels -
// "Open the valve on VALVE-09" is a lot more use to an operator than a MAC address.
public sealed record Suggestion(
    SuggestionKind Kind,
    SuggestionSource Source,
    CommandKind? Command,
    string? TargetMac,
    string? SearchTerm,
    string? TriggerToken,
    double Confidence,
    int Observations)
{
    public SuggestedAction? Action =>
        Command is { } kind && TargetMac is { Length: > 0 } mac ? new SuggestedAction(kind, mac) : null;

    // Two suggestions for the same command on the same device are the same suggestion,
    // however they were arrived at.
    public string DedupeKey => $"{Kind}|{Command}|{TargetMac}|{SearchTerm}";
}

public sealed record SuggestionContext(
    IReadOnlyCollection<string> ActiveFaultTokens,
    IReadOnlyCollection<string> SuppressedTokens,
    DateTimeOffset NowUtc);

public sealed record SuggestionEngineStats(
    long ObservedActions,
    int DistinctTriggers,
    int LearnedTransitions,
    long SuggestionsServed,
    long SuggestionsApplied);
