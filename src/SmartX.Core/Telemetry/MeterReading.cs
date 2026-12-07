using System.Globalization;

namespace SmartX.Core.Telemetry;

// A power draw in watts from one smart meter, with the operators needed to combine readings
// directly: total = meter1 + meter2.
public readonly struct MeterReading : IEquatable<MeterReading>, IComparable<MeterReading>, IFormattable
{
    // contributingMeters is how many physical meters this value covers. Carried so an
    // already-combined total cannot be added into another total without it being visible.
    public MeterReading(double watts, DateTimeOffset timestampUtc, int contributingMeters = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(contributingMeters);

        Watts = watts;
        TimestampUtc = timestampUtc;
        ContributingMeters = contributingMeters;
    }

    public double Watts { get; }

    public DateTimeOffset TimestampUtc { get; }

    public int ContributingMeters { get; }

    public bool IsAggregate => ContributingMeters > 1;

    // Zero watts, used as the starting value when summing meters.
    public static MeterReading Zero => new(0d, DateTimeOffset.MinValue, 0);

    // Adds two meters onto one feed. The result keeps the later of the two timestamps, so a
    // running total that starts from Zero carries the time of its most recent reading.
    public static MeterReading operator +(MeterReading left, MeterReading right) =>
        new(left.Watts + right.Watts,
            left.TimestampUtc >= right.TimestampUtc ? left.TimestampUtc : right.TimestampUtc,
            left.ContributingMeters + right.ContributingMeters);

    // The change between two readings, used to show how much draw has moved.
    public static MeterReading operator -(MeterReading left, MeterReading right) =>
        new(left.Watts - right.Watts,
            left.TimestampUtc >= right.TimestampUtc ? left.TimestampUtc : right.TimestampUtc,
            Math.Max(1, left.ContributingMeters));

    // Comparisons use the wattage only. Two readings of the same size are equal as
    // loads, which is the question the dashboard asks; a sample's identity lives on
    // the packet, not here.
    public static bool operator ==(MeterReading left, MeterReading right) => left.Watts.Equals(right.Watts);

    public static bool operator !=(MeterReading left, MeterReading right) => !left.Watts.Equals(right.Watts);

    public static bool operator <(MeterReading left, MeterReading right) => left.Watts < right.Watts;

    public static bool operator >(MeterReading left, MeterReading right) => left.Watts > right.Watts;

    public static bool operator <=(MeterReading left, MeterReading right) => left.Watts <= right.Watts;

    public static bool operator >=(MeterReading left, MeterReading right) => left.Watts >= right.Watts;

    public bool Equals(MeterReading other) => Watts.Equals(other.Watts);

    public override bool Equals(object? obj) => obj is MeterReading other && Equals(other);

    public override int GetHashCode() => Watts.GetHashCode();

    public int CompareTo(MeterReading other) => Watts.CompareTo(other.Watts);

    public override string ToString() => ToString("G", CultureInfo.CurrentCulture);

    public string ToString(string? format, IFormatProvider? formatProvider)
    {
        string watts = Watts.ToString(format is "G" or null ? "N1" : format, formatProvider);

        return IsAggregate
            ? $"{watts} W across {ContributingMeters} meters"
            : $"{watts} W";
    }
}
