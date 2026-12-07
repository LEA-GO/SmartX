using System.Diagnostics.CodeAnalysis;

namespace SmartX.Core.Commands;

// The operator's command history. Undo pops the most recent command and a second stack holds
// what was undone for redo. A new command clears redo, because the history has branched.
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix",
    Justification = "The design calls for this structure, and it really is a stack.")]
public sealed class CommandUndoStack
{
    public const int MaxDepth = 100;

    private readonly Stack<CommandRecord> _undo = new();
    private readonly Stack<CommandRecord> _redo = new();
    private readonly Lock _gate = new();

    public int UndoDepth
    {
        get { lock (_gate) { return _undo.Count; } }
    }

    public int RedoDepth
    {
        get { lock (_gate) { return _redo.Count; } }
    }

    public void Record(CommandRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        lock (_gate)
        {
            _undo.Push(record);
            _redo.Clear();

            if (_undo.Count > MaxDepth)
            {
                TrimOldest();
            }
        }
    }

    // Peek then complete, so a command only moves across once its effects have actually
    // been put back.
    public bool TryPeekUndo(out CommandRecord record)
    {
        lock (_gate)
        {
            return _undo.TryPeek(out record!);
        }
    }

    public bool TryPeekRedo(out CommandRecord record)
    {
        lock (_gate)
        {
            return _redo.TryPeek(out record!);
        }
    }

    public bool CompleteUndo()
    {
        lock (_gate)
        {
            if (!_undo.TryPop(out CommandRecord? record))
            {
                return false;
            }

            _redo.Push(record);
            return true;
        }
    }

    public bool CompleteRedo()
    {
        lock (_gate)
        {
            if (!_redo.TryPop(out CommandRecord? record))
            {
                return false;
            }

            _undo.Push(record);
            return true;
        }
    }

    // Newest first.
    public IReadOnlyList<CommandRecord> UndoStack(int take = 10)
    {
        lock (_gate)
        {
            return [.. _undo.Take(take)];
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _undo.Clear();
            _redo.Clear();
        }
    }

    // A stack cannot remove from its bottom, so it gets rebuilt. This only runs once per
    // command past the limit, not on every push.
    private void TrimOldest()
    {
        CommandRecord[] kept = [.. _undo.Take(MaxDepth)];

        _undo.Clear();

        for (int i = kept.Length - 1; i >= 0; i--)
        {
            _undo.Push(kept[i]);
        }
    }
}
