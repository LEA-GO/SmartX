using System.Runtime.CompilerServices;
using SmartX.Core.Telemetry;

namespace SmartX.Core.Tests;

public sealed class TelemetryPacketTests
{
    private static readonly MacAddress Probe = MacAddress.Parse("A4:CF:12:9B:04:7E");
    private static readonly DateTimeOffset T0 = new(2026, 9, 2, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PacketCarriesItsPayloadUnchanged()
    {
        var packet = new TelemetryPacket<float>(Probe, SensorCategory.Environmental, 41.5f, 1, T0);

        Assert.Equal(Probe, packet.Source);
        Assert.Equal(41.5f, packet.Payload);
        Assert.Equal(SensorCategory.Environmental, packet.Category);
        Assert.Equal(1, packet.Sequence);
    }

    [Fact]
    public void PacketsWithTheSameSourceAndSequenceAreEqual()
    {
        var left = new TelemetryPacket<int>(Probe, SensorCategory.PowerConsumption, 2400, 7, T0);
        var right = new TelemetryPacket<int>(Probe, SensorCategory.PowerConsumption, 2400, 7, T0);

        Assert.True(left == right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    [Fact]
    public void PacketsWithDifferentSequencesAreNotEqual()
    {
        var left = new TelemetryPacket<int>(Probe, SensorCategory.PowerConsumption, 2400, 7, T0);
        var right = new TelemetryPacket<int>(Probe, SensorCategory.PowerConsumption, 2400, 8, T0);

        Assert.True(left != right);
    }

    // The generic constraint keeps the payload inline. A packet holding an object would box the
    // float on every one of these iterations.
    [Fact]
    public void ValuePayloadsAreNotBoxed()
    {
        for (int i = 0; i < 100; i++)
        {
            Consume(new TelemetryPacket<float>(Probe, SensorCategory.Environmental, i, i, T0));
        }

        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 50_000; i++)
        {
            Consume(new TelemetryPacket<float>(Probe, SensorCategory.Environmental, i, i, T0));
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Consume(in TelemetryPacket<float> packet) => _ = packet.Payload;
}

public sealed class MeterReadingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 2, 10, 0, 0, TimeSpan.Zero);

    // The example from the specification: total = meter1 + meter2.
    [Fact]
    public void AdditionCombinesTwoMeters()
    {
        var meter1 = new MeterReading(1200d, T0);
        var meter2 = new MeterReading(830.5d, T0.AddSeconds(2));

        MeterReading total = meter1 + meter2;

        Assert.Equal(2030.5d, total.Watts);
        Assert.Equal(2, total.ContributingMeters);
        Assert.True(total.IsAggregate);
    }

    [Fact]
    public void AdditionKeepsTheLaterTimestamp()
    {
        var early = new MeterReading(100d, T0);
        var late = new MeterReading(100d, T0.AddMinutes(5));

        Assert.Equal(T0.AddMinutes(5), (early + late).TimestampUtc);
        Assert.Equal(T0.AddMinutes(5), (late + early).TimestampUtc);
    }

    [Fact]
    public void SubtractionGivesTheChangeInDraw()
    {
        var before = new MeterReading(1200d, T0);
        var after = new MeterReading(1850d, T0.AddSeconds(1));

        MeterReading delta = after - before;

        Assert.Equal(650d, delta.Watts);
        Assert.Equal(1, delta.ContributingMeters);
    }

    [Fact]
    public void ComparisonsOrderByWattage()
    {
        var small = new MeterReading(100d, T0);
        var large = new MeterReading(900d, T0);

        Assert.True(small < large);
        Assert.True(large > small);
        Assert.True(small <= large);
        Assert.True(large >= small);
        Assert.True(small != large);
        Assert.Equal(-1, small.CompareTo(large));
    }

    [Fact]
    public void ReadingsOfTheSameSizeAreEqualWhateverTheTimestamp()
    {
        var left = new MeterReading(500d, T0);
        var right = new MeterReading(500d, T0.AddHours(3));

        Assert.True(left == right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    // Zero is the starting value when summing a set of meters.
    [Fact]
    public void SummingFromZeroGivesTheTotalAndTheCount()
    {
        MeterReading[] board = [new(1200d, T0), new(830d, T0), new(415d, T0)];

        MeterReading total = MeterReading.Zero;

        foreach (MeterReading meter in board)
        {
            total += meter;
        }

        Assert.Equal(2445d, total.Watts);
        Assert.Equal(3, total.ContributingMeters);
    }

    [Fact]
    public void ToStringMarksACombinedReading()
    {
        var single = new MeterReading(1200d, T0);
        MeterReading combined = single + new MeterReading(300d, T0);

        Assert.DoesNotContain("across", single.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("across 2 meters", combined.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ConstructorRejectsNegativeMeterCount() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeterReading(100d, T0, -1));
}
