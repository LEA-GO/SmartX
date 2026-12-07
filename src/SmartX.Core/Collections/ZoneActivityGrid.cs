namespace SmartX.Core.Collections;

// Packet counts per zone per time bucket for the activity heatmap. Every zone has a cell in
// every bucket, so a rectangular array fits here.
public sealed class ZoneActivityGrid
{
    private readonly int[,] _counts;
    private readonly string[] _zoneNames;

    public ZoneActivityGrid(IReadOnlyList<string> zoneNames, int bucketCount)
    {
        ArgumentNullException.ThrowIfNull(zoneNames);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bucketCount);

        if (zoneNames.Count == 0)
        {
            throw new ArgumentException("At least one zone is required.", nameof(zoneNames));
        }

        _zoneNames = [.. zoneNames];
        _counts = new int[_zoneNames.Length, bucketCount];
    }

    public int ZoneCount => _counts.GetLength(0);

    public int BucketCount => _counts.GetLength(1);

    public IReadOnlyList<string> ZoneNames => _zoneNames;

    public int this[int zoneIndex, int bucketIndex]
    {
        get
        {
            ValidateIndices(zoneIndex, bucketIndex);
            return _counts[zoneIndex, bucketIndex];
        }
    }

    // Returns false when the zone or bucket is unknown.
    public bool TryRecord(string zoneName, int bucketIndex)
    {
        int zoneIndex = Array.IndexOf(_zoneNames, zoneName);

        if (zoneIndex < 0 || bucketIndex < 0 || bucketIndex >= BucketCount)
        {
            return false;
        }

        _counts[zoneIndex, bucketIndex]++;
        return true;
    }

    // Used when the grid is rebuilt for a new zone and existing counts move across.
    public void SetCount(int zoneIndex, int bucketIndex, int count)
    {
        ValidateIndices(zoneIndex, bucketIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        _counts[zoneIndex, bucketIndex] = count;
    }

    // Drops the oldest bucket and clears the newest, giving a rolling window.
    public void ShiftLeft()
    {
        for (int zone = 0; zone < ZoneCount; zone++)
        {
            for (int bucket = 0; bucket < BucketCount - 1; bucket++)
            {
                _counts[zone, bucket] = _counts[zone, bucket + 1];
            }

            _counts[zone, BucketCount - 1] = 0;
        }
    }

    // Converts to rows for JSON, which has no two-dimensional array form.
    public int[][] ToRows()
    {
        var rows = new int[ZoneCount][];

        for (int zone = 0; zone < ZoneCount; zone++)
        {
            var row = new int[BucketCount];

            for (int bucket = 0; bucket < BucketCount; bucket++)
            {
                row[bucket] = _counts[zone, bucket];
            }

            rows[zone] = row;
        }

        return rows;
    }

    private void ValidateIndices(int zoneIndex, int bucketIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(zoneIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(zoneIndex, ZoneCount);
        ArgumentOutOfRangeException.ThrowIfNegative(bucketIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(bucketIndex, BucketCount);
    }
}
