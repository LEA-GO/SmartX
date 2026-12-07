using SmartX.Core.Telemetry;

namespace SmartX.Core.Collections;

// Stages incoming telemetry in a jagged array, one row per batch, then hands it on as a List.
// Batches differ in length, and a rectangular array would size every row to the longest one.
public sealed class TelemetryBatchBuffer<T>
    where T : struct
{
    private readonly TelemetryPacket<T>[][] _batches;
    private int _nextRow;
    private int _stagedPackets;

    public TelemetryBatchBuffer(int maxBatches)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBatches);
        _batches = new TelemetryPacket<T>[maxBatches][];
    }

    public int MaxBatches => _batches.Length;

    public int BatchCount => _nextRow;

    public int StagedPackets => _stagedPackets;

    public bool IsFull => _nextRow == _batches.Length;

    public ReadOnlySpan<TelemetryPacket<T>> GetBatch(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _nextRow);
        return _batches[index];
    }

    public int BatchLength(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _nextRow);
        return _batches[index].Length;
    }

    // Returns false when the buffer is full and needs flushing first.
    public bool TryStage(ReadOnlySpan<TelemetryPacket<T>> batch)
    {
        if (IsFull)
        {
            return false;
        }

        var row = new TelemetryPacket<T>[batch.Length];
        batch.CopyTo(row);

        _batches[_nextRow++] = row;
        _stagedPackets += batch.Length;
        return true;
    }

    // Moves every staged batch into a single list and clears the buffer. The list is created at
    // its final size so it only allocates once.
    public List<TelemetryPacket<T>> Flush()
    {
        var flattened = new List<TelemetryPacket<T>>(_stagedPackets);

        for (int row = 0; row < _nextRow; row++)
        {
            flattened.AddRange(_batches[row].AsSpan());
            _batches[row] = null!;
        }

        _nextRow = 0;
        _stagedPackets = 0;
        return flattened;
    }

    public void Clear()
    {
        for (int row = 0; row < _nextRow; row++)
        {
            _batches[row] = null!;
        }

        _nextRow = 0;
        _stagedPackets = 0;
    }

    // How many slots a rectangular array would have needed for the same batches. The snapshot
    // reports it as rectangularSlots, beside jaggedSlots, and the Staging tab shows both.
    public int RectangularEquivalentSlots()
    {
        if (_nextRow == 0)
        {
            return 0;
        }

        int longest = 0;
        for (int row = 0; row < _nextRow; row++)
        {
            longest = Math.Max(longest, _batches[row].Length);
        }

        return _nextRow * longest;
    }
}
