using SmartX.Core.Commands;

namespace SmartX.Core.Tests;

// Covers the stack behind the dashboard's undo button: the last override issued is the first
// one taken back.
public sealed class CommandUndoStackTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 14, 9, 0, 0, TimeSpan.Zero);

    private static CommandRecord Command(string label, CommandKind kind = CommandKind.OpenValve) =>
        new(
            Guid.NewGuid(),
            kind,
            CommandScope.Device("A4:CF:12:9B:04:7E"),
            CommandOrigin.Operator,
            "operator@smartx.local",
            T0,
            [new DeviceEffect("A4:CF:12:9B:04:7E", DeviceOverride.None, new DeviceOverride(true, false))],
            label);

    [Fact]
    public void NewHistory_HasNothingToUndoOrRedo()
    {
        var history = new CommandUndoStack();

        Assert.Equal(0, history.UndoDepth);
        Assert.Equal(0, history.RedoDepth);
        Assert.False(history.TryPeekUndo(out _));
        Assert.False(history.CompleteUndo());
    }

    [Fact]
    public void UndoTakesTheMostRecentCommandFirst()
    {
        var history = new CommandUndoStack();
        history.Record(Command("first"));
        history.Record(Command("second"));

        Assert.True(history.TryPeekUndo(out CommandRecord top));
        Assert.Equal("second", top.Summary);
        Assert.Equal(2, history.UndoDepth);
    }

    [Fact]
    public void CompletingAnUndoMovesTheCommandOntoTheRedoStack()
    {
        var history = new CommandUndoStack();
        history.Record(Command("shut down zone", CommandKind.ShutDownZone));

        Assert.True(history.CompleteUndo());
        Assert.Equal(0, history.UndoDepth);
        Assert.Equal(1, history.RedoDepth);

        Assert.True(history.TryPeekRedo(out CommandRecord undone));
        Assert.Equal("shut down zone", undone.Summary);
    }

    [Fact]
    public void RedoPutsTheCommandBackOnTheUndoStack()
    {
        var history = new CommandUndoStack();
        history.Record(Command("open valve"));
        history.CompleteUndo();

        Assert.True(history.CompleteRedo());
        Assert.Equal(1, history.UndoDepth);
        Assert.Equal(0, history.RedoDepth);
    }

    // Issuing a fresh command after an undo branches the history, so what was undone is no
    // longer the future and must not be reachable by redo.
    [Fact]
    public void IssuingANewCommandClearsTheRedoStack()
    {
        var history = new CommandUndoStack();
        history.Record(Command("first"));
        history.CompleteUndo();

        Assert.Equal(1, history.RedoDepth);

        history.Record(Command("second"));

        Assert.Equal(0, history.RedoDepth);
        Assert.False(history.TryPeekRedo(out _));
    }

    [Fact]
    public void UndoStack_ReturnsNewestFirst()
    {
        var history = new CommandUndoStack();
        history.Record(Command("oldest"));
        history.Record(Command("middle"));
        history.Record(Command("newest"));

        Assert.Equal(
            ["newest", "middle", "oldest"],
            history.UndoStack().Select(c => c.Summary));
    }

    // The history is bounded so a gateway left running for weeks cannot accumulate every
    // command ever issued; the oldest are the ones nobody is going to revert.
    [Fact]
    public void HistoryBeyondMaxDepth_DropsTheOldestCommands()
    {
        var history = new CommandUndoStack();

        for (int i = 0; i < CommandUndoStack.MaxDepth + 10; i++)
        {
            history.Record(Command($"command-{i}"));
        }

        Assert.Equal(CommandUndoStack.MaxDepth, history.UndoDepth);

        Assert.True(history.TryPeekUndo(out CommandRecord newest));
        Assert.Equal($"command-{CommandUndoStack.MaxDepth + 9}", newest.Summary);

        IReadOnlyList<CommandRecord> kept = history.UndoStack(CommandUndoStack.MaxDepth);
        Assert.Equal("command-10", kept[^1].Summary);
    }

    [Fact]
    public void Clear_EmptiesBothStacks()
    {
        var history = new CommandUndoStack();
        history.Record(Command("first"));
        history.CompleteUndo();
        history.Record(Command("second"));

        history.Clear();

        Assert.Equal(0, history.UndoDepth);
        Assert.Equal(0, history.RedoDepth);
    }

    // A command that changed nothing has nothing to put back.
    [Fact]
    public void CommandWithNoEffects_IsNotReversible()
    {
        var record = new CommandRecord(
            Guid.NewGuid(),
            CommandKind.CloseValve,
            CommandScope.ZoneWide("Greenhouse 1"),
            CommandOrigin.Operator,
            "operator@smartx.local",
            T0,
            [],
            "no valves in zone");

        Assert.False(record.IsReversible);
        Assert.Equal(0, record.AffectedDevices);
    }
}
