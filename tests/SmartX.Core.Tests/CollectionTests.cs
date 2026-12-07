using SmartX.Core.Collections;
using SmartX.Core.Telemetry;

namespace SmartX.Core.Tests;

public sealed class RingBufferTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ConstructorRejectsNonPositiveCapacity(int capacity) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new RingBuffer<int>(capacity));

    [Fact]
    public void NewBufferIsEmpty()
    {
        var buffer = new RingBuffer<int>(4);

        Assert.True(buffer.IsEmpty);
        Assert.False(buffer.IsFull);
        Assert.Empty(buffer);
        Assert.Equal(4, buffer.Capacity);
        Assert.Throws<InvalidOperationException>(() => buffer.Newest);
        Assert.Throws<InvalidOperationException>(() => buffer.Oldest);
    }

    // Count never exceeds Capacity, so the memory used is bounded.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(64)]
    public void CountNeverExceedsCapacity(int capacity)
    {
        var buffer = new RingBuffer<int>(capacity);

        for (int i = 0; i < (capacity * 5) + 3; i++)
        {
            buffer.Add(i);
            Assert.True(buffer.Count <= buffer.Capacity);
        }

        Assert.True(buffer.IsFull);
        Assert.Equal(capacity, buffer.Count);
    }

    // After more writes than it can hold, the buffer keeps the latest items.
    [Theory]
    [InlineData(4, 0)]
    [InlineData(4, 1)]
    [InlineData(4, 9)]
    [InlineData(1, 5)]
    public void OverflowKeepsTheMostRecentItems(int capacity, int extra)
    {
        var buffer = new RingBuffer<int>(capacity);
        int total = capacity + extra;

        for (int i = 0; i < total; i++)
        {
            buffer.Add(i);
        }

        Assert.Equal([.. Enumerable.Range(total - capacity, capacity)], buffer.ToArray());
    }

    [Fact]
    public void IndexerReadsOldestFirst()
    {
        var buffer = new RingBuffer<string>(3);
        buffer.Add("a");
        buffer.Add("b");
        buffer.Add("c");
        buffer.Add("d");

        Assert.Equal("b", buffer[0]);
        Assert.Equal("d", buffer[2]);
        Assert.Equal("b", buffer.Oldest);
        Assert.Equal("d", buffer.Newest);
    }

    [Fact]
    public void IndexerRejectsOutOfRangeIndex()
    {
        var buffer = new RingBuffer<int>(4);
        buffer.Add(1);

        Assert.Throws<ArgumentOutOfRangeException>(() => buffer[-1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer[1]);
    }

    [Fact]
    public void AddReportsWhetherItOverwrote()
    {
        var buffer = new RingBuffer<int>(2);

        Assert.False(buffer.Add(1));
        Assert.False(buffer.Add(2));
        Assert.True(buffer.Add(3));
    }

    // Enumeration must agree with the indexer, including past the wrap point.
    [Fact]
    public void EnumerationMatchesIndexedOrder()
    {
        var buffer = new RingBuffer<int>(5);

        for (int i = 0; i < 13; i++)
        {
            buffer.Add(i);
        }

        Assert.Equal([8, 9, 10, 11, 12], buffer.ToList());
        Assert.Equal([.. Enumerable.Range(0, buffer.Count).Select(i => buffer[i])], buffer.ToList());
    }

    [Fact]
    public void CopyToHandlesTheWrappedLayout()
    {
        var buffer = new RingBuffer<int>(4);

        for (int i = 0; i < 6; i++)
        {
            buffer.Add(i);
        }

        Span<int> destination = stackalloc int[4];
        buffer.CopyTo(destination);

        Assert.Equal([2, 3, 4, 5], destination.ToArray());
    }

    [Fact]
    public void CopyToRejectsAShortDestination()
    {
        var buffer = new RingBuffer<int>(4);
        buffer.Add(1);
        buffer.Add(2);

        Assert.Throws<ArgumentException>(() => buffer.CopyTo(new int[1]));
    }

    [Fact]
    public void ClearEmptiesTheBufferButKeepsCapacity()
    {
        var buffer = new RingBuffer<int>(4);
        buffer.Add(1);
        buffer.Add(2);

        buffer.Clear();

        Assert.True(buffer.IsEmpty);
        Assert.Empty(buffer);
        Assert.Equal(4, buffer.Capacity);

        buffer.Add(9);
        Assert.Equal([9], buffer.ToArray());
    }

    [Fact]
    public void CapacityOfOneAlwaysHoldsTheNewestItem()
    {
        var buffer = new RingBuffer<int>(1);

        for (int i = 0; i < 5; i++)
        {
            buffer.Add(i);
            Assert.Single(buffer);
            Assert.Equal(i, buffer.Newest);
        }
    }

    // The runtime can occasionally allocate on this thread by itself, so the loop is measured
    // five times and the quietest run must be zero. A buffer that allocated could never get there.
    [Fact]
    public void AddingDoesNotAllocate()
    {
        var buffer = new RingBuffer<double>(128);

        for (int i = 0; i < 512; i++)
        {
            buffer.Add(i);
        }

        long fewest = long.MaxValue;

        for (int run = 0; run < 5; run++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();

            for (int i = 0; i < 100_000; i++)
            {
                buffer.Add(i);
            }

            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.Equal(0, fewest);
    }
}

public sealed class TelemetryBatchBufferTests
{
    private static readonly MacAddress Probe = MacAddress.Parse("A4:CF:12:9B:04:7E");
    private static readonly DateTimeOffset T0 = new(2026, 9, 2, 10, 0, 0, TimeSpan.Zero);

    private static TelemetryPacket<float>[] Batch(int length, int seed) =>
        [.. Enumerable.Range(0, length).Select(i =>
            new TelemetryPacket<float>(Probe, SensorCategory.Environmental, seed + i, seed + i, T0))];

    [Fact]
    public void ConstructorRejectsNonPositiveCapacity() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new TelemetryBatchBuffer<float>(0));

    // Each row is sized to its own batch, which is the point of the jagged array.
    [Fact]
    public void RowsKeepTheirIndividualLengths()
    {
        var buffer = new TelemetryBatchBuffer<float>(4);

        Assert.True(buffer.TryStage(Batch(3, 0)));
        Assert.True(buffer.TryStage(Batch(7, 100)));
        Assert.True(buffer.TryStage(Batch(1, 200)));

        Assert.Equal(3, buffer.BatchCount);
        Assert.Equal(3, buffer.BatchLength(0));
        Assert.Equal(7, buffer.BatchLength(1));
        Assert.Equal(1, buffer.BatchLength(2));
        Assert.Equal(11, buffer.StagedPackets);
    }

    [Fact]
    public void TryStageReturnsFalseWhenFull()
    {
        var buffer = new TelemetryBatchBuffer<float>(2);

        Assert.True(buffer.TryStage(Batch(1, 0)));
        Assert.True(buffer.TryStage(Batch(1, 1)));
        Assert.False(buffer.TryStage(Batch(1, 2)));
        Assert.True(buffer.IsFull);
    }

    [Fact]
    public void FlushMovesEverythingIntoOneListInOrder()
    {
        var buffer = new TelemetryBatchBuffer<float>(4);
        buffer.TryStage(Batch(2, 0));
        buffer.TryStage(Batch(3, 10));

        List<TelemetryPacket<float>> flushed = buffer.Flush();

        Assert.Equal([0f, 1f, 10f, 11f, 12f], flushed.Select(p => p.Payload));
        Assert.Equal(0, buffer.BatchCount);
        Assert.Equal(0, buffer.StagedPackets);
    }

    // Capacity equal to count shows the list was created at its final size.
    [Fact]
    public void FlushCreatesTheListAtItsFinalSize()
    {
        var buffer = new TelemetryBatchBuffer<float>(4);
        buffer.TryStage(Batch(5, 0));
        buffer.TryStage(Batch(6, 10));

        List<TelemetryPacket<float>> flushed = buffer.Flush();

        Assert.Equal(11, flushed.Count);
        Assert.Equal(11, flushed.Capacity);
    }

    [Fact]
    public void GetBatchReturnsTheStagedRow()
    {
        var buffer = new TelemetryBatchBuffer<float>(2);
        buffer.TryStage(Batch(3, 42));

        ReadOnlySpan<TelemetryPacket<float>> row = buffer.GetBatch(0);

        Assert.Equal(3, row.Length);
        Assert.Equal(42f, row[0].Payload);
    }

    [Fact]
    public void GetBatchRejectsAnUnstagedIndex()
    {
        var buffer = new TelemetryBatchBuffer<float>(2);
        buffer.TryStage(Batch(1, 0));

        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.BatchLength(1));
    }

    // Rows of 3, 7 and 1 use 11 slots where a rectangular array would need 21.
    [Fact]
    public void RectangularEquivalentShowsTheWastedSlots()
    {
        var buffer = new TelemetryBatchBuffer<float>(4);
        buffer.TryStage(Batch(3, 0));
        buffer.TryStage(Batch(7, 0));
        buffer.TryStage(Batch(1, 0));

        Assert.Equal(11, buffer.StagedPackets);
        Assert.Equal(21, buffer.RectangularEquivalentSlots());
    }

    [Fact]
    public void ClearDiscardsStagedBatches()
    {
        var buffer = new TelemetryBatchBuffer<float>(4);
        buffer.TryStage(Batch(3, 0));

        buffer.Clear();

        Assert.Equal(0, buffer.BatchCount);
        Assert.Equal(0, buffer.StagedPackets);
    }
}

public sealed class ZoneActivityGridTests
{
    private static ZoneActivityGrid NewGrid() => new(["Zone 1", "Zone 2", "Zone 3"], 4);

    [Fact]
    public void ConstructorRejectsEmptyZones() =>
        Assert.Throws<ArgumentException>(() => new ZoneActivityGrid([], 4));

    [Fact]
    public void ConstructorRejectsNonPositiveBucketCount() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ZoneActivityGrid(["Zone 1"], 0));

    [Fact]
    public void DimensionsMatchConstruction()
    {
        ZoneActivityGrid grid = NewGrid();

        Assert.Equal(3, grid.ZoneCount);
        Assert.Equal(4, grid.BucketCount);
        Assert.Equal(["Zone 1", "Zone 2", "Zone 3"], grid.ZoneNames);
    }

    [Fact]
    public void TryRecordFindsZonesByNameAndIgnoresUnknownOnes()
    {
        ZoneActivityGrid grid = NewGrid();

        Assert.True(grid.TryRecord("Zone 2", 1));
        Assert.True(grid.TryRecord("Zone 2", 1));
        Assert.False(grid.TryRecord("Zone 99", 1));
        Assert.False(grid.TryRecord("Zone 2", 99));

        Assert.Equal(2, grid[1, 1]);
        Assert.Equal(0, grid[0, 0]);
    }

    [Fact]
    public void SetCountRejectsOutOfRangeIndices()
    {
        ZoneActivityGrid grid = NewGrid();

        Assert.Throws<ArgumentOutOfRangeException>(() => grid.SetCount(3, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.SetCount(0, 4, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.SetCount(0, 0, -1));
    }

    [Fact]
    public void ShiftLeftDropsTheOldestBucketAndClearsTheNewest()
    {
        ZoneActivityGrid grid = NewGrid();
        grid.SetCount(0, 0, 5);
        grid.SetCount(0, 1, 7);
        grid.SetCount(0, 3, 9);

        grid.ShiftLeft();

        Assert.Equal(7, grid[0, 0]);
        Assert.Equal(9, grid[0, 2]);
        Assert.Equal(0, grid[0, 3]);
    }

    [Fact]
    public void ToRowsProducesTheShapeSentToTheClient()
    {
        ZoneActivityGrid grid = NewGrid();
        grid.TryRecord("Zone 2", 2);

        int[][] rows = grid.ToRows();

        Assert.Equal(3, rows.Length);
        Assert.Equal(4, rows[0].Length);
        Assert.Equal(1, rows[1][2]);
    }
}
