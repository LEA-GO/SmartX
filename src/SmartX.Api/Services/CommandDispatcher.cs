using SmartX.Core.Commands;
using SmartX.Core.Contracts;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Services;

// Carries out manual overrides, keeps the log of what was sent, and can take the last one
// back.

// Overrides live in a Dictionary keyed by MAC address, so the simulator asking "is this
// valve being held open" costs one lookup per reading rather than a walk over the fleet.
// The log is a SortedDictionary keyed by the moment each command was issued, so the stream
// is in order without being sorted on every render.
public sealed class CommandDispatcher
{
    public const int LogCapacity = 200;

    private readonly Dictionary<MacAddress, DeviceOverride> _overrides = [];
    private readonly SortedDictionary<DateTimeOffset, CommandLogEntryDto> _log = [];
    private readonly CommandUndoStack _history = new();
    private readonly Lock _gate = new();
    private readonly Lock _revertGate = new();

    private readonly DeviceRegistry _registry;
    private readonly SuggestionService _suggestions;
    private readonly ILogger<CommandDispatcher> _logger;

    public CommandDispatcher(
        DeviceRegistry registry,
        SuggestionService suggestions,
        ILogger<CommandDispatcher> logger)
    {
        _registry = registry;
        _suggestions = suggestions;
        _logger = logger;
    }

    // A real node would be told over the network. The simulated fleet listens to this
    // instead, so a valve being held open actually reports as open.
    public event Action<MacAddress, DeviceOverride>? OverrideChanged;

    public DeviceOverride OverrideFor(MacAddress address)
    {
        lock (_gate)
        {
            return _overrides.TryGetValue(address, out DeviceOverride held) ? held : DeviceOverride.None;
        }
    }

    public bool AlertsMuted(string macAddress) =>
        MacAddress.TryParse(macAddress, out MacAddress address) && OverrideFor(address).AlertsMuted;

    public CommandResultDto Issue(
        IssueCommandRequest request,
        string issuedBy,
        DateTimeOffset nowUtc,
        CommandOrigin origin = CommandOrigin.Operator)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!Enum.IsDefined(request.Kind))
        {
            return Rejected($"'{request.Kind}' is not a command this gateway knows.");
        }

        IReadOnlyList<MacAddress> targets = ResolveTargets(request, out string? failure, out CommandScope scope);

        if (failure is not null)
        {
            return Rejected(failure);
        }

        var effects = new List<DeviceEffect>(targets.Count);

        lock (_gate)
        {
            foreach (MacAddress address in targets)
            {
                DeviceOverride before = _overrides.TryGetValue(address, out DeviceOverride held)
                    ? held
                    : DeviceOverride.None;

                DeviceOverride after = Apply(request.Kind, before);

                // A command that would change nothing is not recorded, so undo never has to
                // step over entries that would put back what is already there.
                if (after == before)
                {
                    continue;
                }

                Store(address, after);
                effects.Add(new DeviceEffect(address.ToString(), before, after));
            }
        }

        foreach (DeviceEffect effect in effects)
        {
            Announce(effect.MacAddress, effect.After);
        }

        string summary = Describe(request.Kind, scope, effects.Count);

        var record = new CommandRecord(
            Guid.NewGuid(),
            request.Kind,
            scope,
            origin,
            issuedBy,
            nowUtc,
            effects,
            summary);

        if (record.IsReversible)
        {
            _history.Record(record);
        }

        Log(record, nowUtc);

        // Only device-scoped commands teach the engine. A zone-wide emergency stop is a
        // reaction to something unusual, not a habit worth predicting.
        if (!scope.IsZoneWide && scope.MacAddress is { } mac && effects.Count > 0)
        {
            _suggestions.ObserveCommand(request.Kind, mac, nowUtc);
        }

        _logger.LogInformation("{IssuedBy} issued {Kind} on {Target}.", issuedBy, request.Kind, scope);

        return new CommandResultDto(true, summary, effects.Count, record.Id, Stack(), null);
    }

    public CommandResultDto Undo(string issuedBy, DateTimeOffset nowUtc) =>
        Revert(issuedBy, nowUtc, undo: true);

    public CommandResultDto Redo(string issuedBy, DateTimeOffset nowUtc) =>
        Revert(issuedBy, nowUtc, undo: false);

    // Newest first.
    public IReadOnlyList<CommandLogEntryDto> RecentCommands(int take = 25)
    {
        lock (_gate)
        {
            return [.. _log.Values.Reverse().Take(take)];
        }
    }

    public CommandStackDto Stack()
    {
        string? nextUndo = _history.TryPeekUndo(out CommandRecord undo) ? undo.Summary : null;
        string? nextRedo = _history.TryPeekRedo(out CommandRecord redo) ? redo.Summary : null;

        return new CommandStackDto(_history.UndoDepth, _history.RedoDepth, nextUndo, nextRedo);
    }

    // Commands not worth suggesting, because they would change nothing: a valve already
    // held open does not need opening again.
    public IReadOnlyList<string> SuppressedTokens()
    {
        var tokens = new List<string>();

        lock (_gate)
        {
            foreach ((MacAddress address, DeviceOverride held) in _overrides)
            {
                string mac = address.ToString();

                switch (held.ValveOpen)
                {
                    case true:
                        tokens.Add(Core.Intelligence.ActionToken.ForCommand(CommandKind.OpenValve, mac));
                        break;
                    case false:
                        tokens.Add(Core.Intelligence.ActionToken.ForCommand(CommandKind.CloseValve, mac));
                        break;
                    default:
                        break;
                }

                if (held.AlertsMuted)
                {
                    tokens.Add(Core.Intelligence.ActionToken.ForCommand(CommandKind.MuteAlerts, mac));
                }
            }
        }

        return tokens;
    }

    public IReadOnlyDictionary<string, DeviceOverride> Overrides()
    {
        lock (_gate)
        {
            return _overrides.ToDictionary(
                pair => pair.Key.ToString(),
                pair => pair.Value,
                StringComparer.OrdinalIgnoreCase);
        }
    }

    private CommandResultDto Revert(string issuedBy, DateTimeOffset nowUtc, bool undo)
    {
        // Peeking, restoring and popping have to happen as one step. Two undos arriving
        // together were both reverting the same command and then popping two entries, which
        // left the second one applied but missing from the stack.
        lock (_revertGate)
        {
            return RevertCore(issuedBy, nowUtc, undo);
        }
    }

    private CommandResultDto RevertCore(string issuedBy, DateTimeOffset nowUtc, bool undo)
    {
        CommandRecord record;

        if (undo)
        {
            if (!_history.TryPeekUndo(out record))
            {
                return Rejected("There is nothing to undo.");
            }
        }
        else if (!_history.TryPeekRedo(out record))
        {
            return Rejected("There is nothing to redo.");
        }

        (int applied, int missing) = Restore(record.Effects, toBefore: undo);

        if (undo)
        {
            _history.CompleteUndo();
        }
        else
        {
            _history.CompleteRedo();
        }

        string verb = undo ? "Undid" : "Redid";

        // A device can be removed between issuing a command and reverting it. The rest of
        // the command is still put back, and the operator is told what could not be.
        string summary = missing == 0
            ? $"{verb}: {record.Summary}"
            : $"{verb}: {record.Summary} ({Plural(missing, "device")} no longer registered)";

        var reverted = new CommandRecord(
            Guid.NewGuid(),
            record.Kind,
            record.Scope,
            undo ? CommandOrigin.Undo : CommandOrigin.Redo,
            issuedBy,
            nowUtc,
            record.Effects,
            summary);

        Log(reverted, nowUtc);

        return new CommandResultDto(true, summary, applied, reverted.Id, Stack(), null);
    }

    private (int Applied, int Missing) Restore(IReadOnlyList<DeviceEffect> effects, bool toBefore)
    {
        var announce = new List<(MacAddress Address, DeviceOverride State)>(effects.Count);
        int missing = 0;

        lock (_gate)
        {
            foreach (DeviceEffect effect in effects)
            {
                if (!MacAddress.TryParse(effect.MacAddress, out MacAddress address)
                    || !_registry.Contains(address))
                {
                    missing++;
                    continue;
                }

                DeviceOverride state = toBefore ? effect.Before : effect.After;

                Store(address, state);
                announce.Add((address, state));
            }
        }

        foreach ((MacAddress address, DeviceOverride state) in announce)
        {
            OverrideChanged?.Invoke(address, state);
        }

        return (announce.Count, missing);
    }

    private IReadOnlyList<MacAddress> ResolveTargets(
        IssueCommandRequest request,
        out string? failure,
        out CommandScope scope)
    {
        failure = null;

        if (request.Kind == CommandKind.ShutDownZone || !string.IsNullOrWhiteSpace(request.Zone))
        {
            string? zone = request.Zone;

            if (string.IsNullOrWhiteSpace(zone))
            {
                scope = CommandScope.ZoneWide(string.Empty);
                failure = "Shutting down a zone needs the zone to be named.";
                return [];
            }

            scope = CommandScope.ZoneWide(zone);

            // Only actuators can be shut: a meter has nothing to close.
            return
            [
                .. _registry.LiveStates()
                    .Where(device =>
                        device.AcceptsCommands
                        && string.Equals(device.Zone, zone, StringComparison.OrdinalIgnoreCase))
                    .Select(device => MacAddress.Parse(device.MacAddress)),
            ];
        }

        if (string.IsNullOrWhiteSpace(request.MacAddress)
            || !MacAddress.TryParse(request.MacAddress, out MacAddress address))
        {
            scope = CommandScope.Device(request.MacAddress ?? string.Empty);
            failure = $"'{request.MacAddress}' is not a valid MAC address.";
            return [];
        }

        scope = CommandScope.Device(address.ToString());

        if (!_registry.Contains(address))
        {
            failure = $"Device {address} is not registered.";
            return [];
        }

        return [address];
    }

    private static DeviceOverride Apply(CommandKind kind, DeviceOverride current) => kind switch
    {
        CommandKind.OpenValve => current with { ValveOpen = true },
        CommandKind.CloseValve => current with { ValveOpen = false },
        CommandKind.ShutDownZone => current with { ValveOpen = false },
        CommandKind.ReleaseValve => current with { ValveOpen = null },
        CommandKind.MuteAlerts => current with { AlertsMuted = true },
        CommandKind.UnmuteAlerts => current with { AlertsMuted = false },
        _ => current,
    };

    // An override of nothing is the same as no entry, which keeps the map small.
    private void Store(MacAddress address, DeviceOverride state)
    {
        if (state.IsActive)
        {
            _overrides[address] = state;
        }
        else
        {
            _overrides.Remove(address);
        }
    }

    private void Announce(string macAddress, DeviceOverride state)
    {
        if (MacAddress.TryParse(macAddress, out MacAddress address))
        {
            OverrideChanged?.Invoke(address, state);
        }
    }

    // The request carries a MAC address, but the log and the undo button are read by an
    // operator, so a command is described by the label the device list shows.
    private string Target(CommandScope scope)
    {
        if (scope.IsZoneWide)
        {
            return $"zone {scope.Zone}";
        }

        if (scope.MacAddress is { } mac
            && MacAddress.TryParse(mac, out MacAddress address)
            && _registry.LiveState(address) is { } device)
        {
            return device.NodeLabel;
        }

        // An address that no longer resolves is still worth naming, even as raw hex.
        return scope.ToString();
    }

    private string Describe(CommandKind kind, CommandScope scope, int affected)
    {
        string target = Target(scope);

        return kind switch
        {
            CommandKind.ShutDownZone => $"Shut down {Plural(affected, "valve")} in {scope.Zone}",
            CommandKind.OpenValve => $"Held {target} open",
            CommandKind.CloseValve => $"Held {target} shut",
            CommandKind.ReleaseValve => $"Released the override on {target}",
            CommandKind.MuteAlerts => $"Muted alerts on {target}",
            CommandKind.UnmuteAlerts => $"Unmuted alerts on {target}",
            _ => $"{kind} on {target}",
        };
    }

    private static string Plural(int count, string noun) =>
        count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    private void Log(CommandRecord record, DateTimeOffset nowUtc)
    {
        var entry = new CommandLogEntryDto(
            record.Id,
            record.Kind,
            record.Kind.ToString(),
            record.Scope.ToString(),
            record.Origin,
            record.IssuedBy,
            record.IssuedUtc,
            record.AffectedDevices,
            record.Summary);

        lock (_gate)
        {
            DateTimeOffset stamp = nowUtc;

            // Two commands can land on the same tick, and the log is keyed by time.
            while (!_log.TryAdd(stamp, entry))
            {
                stamp = stamp.AddTicks(1);
            }

            while (_log.Count > LogCapacity)
            {
                _log.Remove(_log.Keys.First());
            }
        }
    }

    private CommandResultDto Rejected(string error) => new(false, error, 0, null, Stack(), error);
}
