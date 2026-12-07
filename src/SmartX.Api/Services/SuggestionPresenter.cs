using SmartX.Core.Commands;
using SmartX.Core.Contracts;
using SmartX.Core.Faults;
using SmartX.Core.Intelligence;

namespace SmartX.Api.Services;

// Turns a suggestion into something an operator can read. The engine works in MAC
// addresses because those are stable keys; nobody wants to read them on a dashboard, so
// the node labels are put back here.
public static class SuggestionPresenter
{
    public static SuggestionDto Describe(
        Suggestion suggestion,
        IReadOnlyDictionary<string, DeviceLiveState> devices,
        IReadOnlyDictionary<string, FaultDto> faults)
    {
        string target = Label(suggestion.TargetMac, devices);

        string title = suggestion.Kind switch
        {
            SuggestionKind.RunCommand when suggestion.Command is { } command => $"{Verb(command)} on {target}",
            SuggestionKind.Investigate => $"Check {target}",
            _ => $"Search \"{suggestion.SearchTerm}\"",
        };

        return new SuggestionDto(
            title,
            Reason(suggestion, devices, faults),
            suggestion.Confidence,
            suggestion.Observations,
            suggestion.TargetMac,
            suggestion.Command,
            suggestion.Source.ToString());
    }

    private static string Reason(
        Suggestion suggestion,
        IReadOnlyDictionary<string, DeviceLiveState> devices,
        IReadOnlyDictionary<string, FaultDto> faults)
    {
        if (suggestion.Source == SuggestionSource.Rule)
        {
            return RuleReason(suggestion, devices, faults);
        }

        string trigger = Trigger(suggestion.TriggerToken, devices);

        return suggestion.Kind switch
        {
            SuggestionKind.RunCommand => $"Issued {suggestion.Observations} times after {trigger}.",
            SuggestionKind.Investigate => $"Followed {suggestion.Observations} times after {trigger}.",
            _ => $"Searched {suggestion.Observations} times after {trigger}.",
        };
    }

    private static string RuleReason(
        Suggestion suggestion,
        IReadOnlyDictionary<string, DeviceLiveState> devices,
        IReadOnlyDictionary<string, FaultDto> faults)
    {
        if (suggestion.TriggerToken is not { } token
            || !ActionToken.TryReadFault(token, out string kind, out string faultMac))
        {
            return "Recommended from the fleet's current state.";
        }

        string source = Label(faultMac, devices);
        string detail = faults.TryGetValue(faultMac, out FaultDto? fault) ? fault.Message : string.Empty;

        if (suggestion.Kind == SuggestionKind.RunCommand)
        {
            string zone = devices.TryGetValue(faultMac, out DeviceLiveState device) ? device.Zone : "this zone";

            return $"{source} is {Wording(kind)} and this valve waters {zone}.";
        }

        return string.IsNullOrEmpty(detail) ? $"{source} is {Wording(kind)}." : detail;
    }

    private static string Trigger(string? token, IReadOnlyDictionary<string, DeviceLiveState> devices)
    {
        if (token is null)
        {
            return "the last thing that happened";
        }

        if (ActionToken.TryReadFault(token, out string faultKind, out string faultMac))
        {
            return $"{Label(faultMac, devices)} went {Wording(faultKind)}";
        }

        if (ActionToken.TryReadCommand(token, out CommandKind command, out string commandMac))
        {
            return $"{Verb(command).ToLowerInvariant()} on {Label(commandMac, devices)}";
        }

        return ActionToken.TryReadSearch(token, out string term)
            ? $"a search for \"{term}\""
            : "the last thing that happened";
    }

    private static string Label(string? macAddress, IReadOnlyDictionary<string, DeviceLiveState> devices)
    {
        if (string.IsNullOrEmpty(macAddress))
        {
            return "this node";
        }

        return devices.TryGetValue(macAddress, out DeviceLiveState device) ? device.NodeLabel : macAddress;
    }

    // FaultKind.OutOfRange reads as "outofrange" if it is just lowercased.
    private static string Wording(string faultKind) =>
        Enum.TryParse(faultKind, out FaultKind kind) ? Wording(kind) : faultKind.ToLowerInvariant();

    private static string Wording(FaultKind kind) => kind switch
    {
        FaultKind.Critical => "critical",
        FaultKind.OutOfRange => "out of range",
        _ => "offline",
    };

    private static string Verb(CommandKind kind) => kind switch
    {
        CommandKind.OpenValve => "Open the valve",
        CommandKind.CloseValve => "Shut the valve",
        CommandKind.ReleaseValve => "Release the override",
        CommandKind.MuteAlerts => "Mute alerts",
        CommandKind.UnmuteAlerts => "Unmute alerts",
        CommandKind.ShutDownZone => "Shut down the zone",
        _ => kind.ToString(),
    };
}
