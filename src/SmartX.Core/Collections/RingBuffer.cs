using System.Collections;
using System.Runtime.CompilerServices;

namespace SmartX.Core.Collections;

// A fixed-size circular buffer holding the latest Capacity items, used for the readings behind
// each sparkline. Unlike a List trimmed with RemoveAt(0), adding never shifts items or grows.
public sealed class RingBuffer<T> : IReadOnlyList<T>
{
    private readonly T[] _items;

    // Index the next write goes to.
    private int _head;

    private int _count;

    public RingBuffer(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _items = new T[capacity];
    }

    public int Capacity => _items.Length;

    public int Count => _count;

    public bool IsFull => _count == _items.Length;

    public bool IsEmpty => _count == 0;

    // Index 0 is the oldest item held, Count - 1 the newest.
    public T this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _count);
            return _items[PhysicalIndex(index)];
        }
    }

    public T Newest => _count > 0
        ? _items[PhysicalIndex(_count - 1)]
        : throw new InvalidOperationException("The ring buffer is empty.");

    public T Oldest => _count > 0
        ? _items[PhysicalIndex(0)]
        : throw new InvalidOperationException("The ring buffer is empty.");

    // Returns true if this write overwrote an older item.
    public bool Add(T item)
    {
        bool evicted = IsFull;

        _items[_head] = item;
        _head = _head + 1 == _items.Length ? 0 : _head + 1;

        if (!evicted)
        {
            _count++;
        }

        return evicted;
    }

    public void Clear()
    {
        // Only worth clearing when T can hold references, so the buffer does not keep
        // discarded objects alive.
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            Array.Clear(_items);
        }

        _head = 0;
        _count = 0;
    }

    // Copies the items held, oldest first, into a new array.
    public T[] ToArray()
    {
        if (_count == 0)
        {
            return [];
        }

        var result = new T[_count];
        CopyTo(result);
        return result;
    }

    public void CopyTo(Span<T> destination)
    {
        if (destination.Length < _count)
        {
            throw new ArgumentException(
                $"Destination length {destination.Length} is too short for {_count} items.",
                nameof(destination));
        }

        if (_count == 0)
        {
            return;
        }

        // The items held are at most two runs in the array, so two block copies cover
        // both the wrapped and unwrapped cases.
        int start = PhysicalIndex(0);
        int firstRun = Math.Min(_count, _items.Length - start);

        _items.AsSpan(start, firstRun).CopyTo(destination);

        if (firstRun < _count)
        {
            _items.AsSpan(0, _count - firstRun).CopyTo(destination[firstRun..]);
        }
    }

    private int PhysicalIndex(int logicalIndex)
    {
        // Once full, the oldest item sits at the write head; before that it sits at 0.
        int start = IsFull ? _head : 0;
        int physical = start + logicalIndex;
        return physical >= _items.Length ? physical - _items.Length : physical;
    }

    public Enumerator GetEnumerator() => new(this);

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public struct Enumerator : IEnumerator<T>
    {
        private readonly RingBuffer<T> _buffer;
        private int _index;

        internal Enumerator(RingBuffer<T> buffer)
        {
            _buffer = buffer;
            _index = -1;
        }

        public readonly T Current => _buffer[_index];

        readonly object? IEnumerator.Current => Current;

        public bool MoveNext() => ++_index < _buffer._count;

        public void Reset() => _index = -1;

        public readonly void Dispose()
        {
        }
    }
}
