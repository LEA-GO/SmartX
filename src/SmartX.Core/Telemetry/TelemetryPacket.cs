namespace SmartX.Core.Telemetry;

// One sample from one node, where T is float for moisture, int for power or bool for a valve.
// The struct constraint stores the payload inline instead of boxing every reading.
public readonly struct TelemetryPacket<T> : IEquatable<TelemetryPacket<T>>
    where T : struct
{
    public TelemetryPacket(
        MacAddress source,
        SensorCategory category,
        T payload,
        long sequence,
        DateTimeOffset timestampUtc)
    {
        Source = source;
        Category = category;
        Payload = payload;
        Sequence = sequence;
        TimestampUtc = timestampUtc;
    }

    public MacAddress Source { get; }

    public SensorCategory Category { get; }

    public T Payload { get; }

    // Per-node counter. Gaps in the sequence show dropped packets without needing an
    // acknowledgement protocol.
    public long Sequence { get; }

    public DateTimeOffset TimestampUtc { get; }

    public bool Equals(TelemetryPacket<T> other) =>
        Source == other.Source
        && Sequence == other.Sequence
        && Category == other.Category
        && TimestampUtc == other.TimestampUtc
        && EqualityComparer<T>.Default.Equals(Payload, other.Payload);

    public override bool Equals(object? obj) => obj is TelemetryPacket<T> other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Source, Sequence, Category, TimestampUtc, Payload);

    public static bool operator ==(TelemetryPacket<T> left, TelemetryPacket<T> right) => left.Equals(right);

    public static bool operator !=(TelemetryPacket<T> left, TelemetryPacket<T> right) => !left.Equals(right);

    public override string ToString() =>
        $"{Source} #{Sequence} {Category.DisplayName()} = {Payload}{Category.Unit()} @ {TimestampUtc:HH:mm:ss.fff}";
}
