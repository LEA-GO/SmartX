using Microsoft.Extensions.Logging.Abstractions;
using SmartX.Api.Services;
using SmartX.Core.Contracts;
using SmartX.Core.Realtime;
using SmartX.Core.Telemetry;

namespace SmartX.Core.Tests;

// Covers how the gateway decides, on the request thread, whether an arriving packet can wait
// its turn. Getting this wrong either delays a real fault or fills the priority queue with
// ordinary traffic.
public sealed class TelemetryIntakeTests
{
    private const string Probe = "A4:CF:12:9B:04:01";
    private const string Meter = "A4:CF:12:9B:04:02";
    private const string Valve = "A4:CF:12:9B:04:03";

    private static readonly DateTimeOffset T0 = new(2026, 10, 14, 9, 0, 0, TimeSpan.Zero);

    private static (DeviceRegistry Registry, TelemetryIntake Intake) Build()
    {
        var registry = new DeviceRegistry(TimeSpan.FromSeconds(12));

        return (registry, new TelemetryIntake(registry, NullLogger<TelemetryIntake>.Instance));
    }

    private static void Register(DeviceRegistry registry, string mac, SensorCategory category) =>
        registry.TryRegister(
            new SensorRegistrationRequest(mac, "Bloubergstrand Farm", "Greenhouse 1", null, "NODE", category, 500),
            MacAddress.Parse(mac),
            isSimulated: true,
            out _);

    // Feeds a settled baseline: twenty readings a unit either side of the centre.
    private static void Warm(DeviceRegistry registry, string mac, SensorCategory category, double centre)
    {
        for (int i = 0; i < 20; i++)
        {
            registry.Ingest(
                new TelemetryIngestRequest(mac, category, centre + (i % 2 == 0 ? -1d : 1d), T0.AddSeconds(i)),
                T0.AddSeconds(i));
        }
    }

    private static TelemetryIngestRequest Packet(string mac, SensorCategory category, double value) =>
        new(mac, category, value, T0.AddMinutes(1));

    // The domain rule from the specification: a hydroponics bed that has lost its water is critical
    // whatever its statistics say, including before it has a baseline at all.
    [Theory]
    [InlineData(0d)]
    [InlineData(2.5d)]
    [InlineData(20d)]
    public void DryMoistureIsCriticalEvenWithoutABaseline(double reading)
    {
        (DeviceRegistry registry, TelemetryIntake intake) = Build();
        Register(registry, Probe, SensorCategory.Environmental);

        Assert.Equal(
            StreamPriority.Critical,
            intake.Classify(Packet(Probe, SensorCategory.Environmental, reading)));
    }

    [Fact]
    public void OrdinaryMoistureIsRoutine()
    {
        (DeviceRegistry registry, TelemetryIntake intake) = Build();
        Register(registry, Probe, SensorCategory.Environmental);
        Warm(registry, Probe, SensorCategory.Environmental, 40d);

        Assert.Equal(
            StreamPriority.Normal,
            intake.Classify(Packet(Probe, SensorCategory.Environmental, 40.5d)));
    }

    [Fact]
    public void AReadingWellOutsideTheBaselineIsCritical()
    {
        (DeviceRegistry registry, TelemetryIntake intake) = Build();
        Register(registry, Meter, SensorCategory.PowerConsumption);
        Warm(registry, Meter, SensorCategory.PowerConsumption, 1_000d);

        Assert.Equal(
            StreamPriority.Critical,
            intake.Classify(Packet(Meter, SensorCategory.PowerConsumption, 1_100d)));
    }

    // Drifting out of range jumps the routine queue without claiming an emergency.
    [Fact]
    public void AReadingJustOutsideTheBaselineIsElevated()
    {
        (DeviceRegistry registry, TelemetryIntake intake) = Build();
        Register(registry, Meter, SensorCategory.PowerConsumption);
        Warm(registry, Meter, SensorCategory.PowerConsumption, 1_000d);

        // The spread here is about one unit, so three and a half units out is between the
        // elevated and critical thresholds.
        Assert.Equal(
            StreamPriority.Elevated,
            intake.Classify(Packet(Meter, SensorCategory.PowerConsumption, 1_003.6d)));
    }

    // A valve reports open or shut, so every legitimate opening is several sigma from its own
    // near-flat baseline. Scoring those would fill the priority queue with valves doing exactly
    // what they are supposed to do.
    [Fact]
    public void ValvesAreNeverUrgentOnDeviationAlone()
    {
        (DeviceRegistry registry, TelemetryIntake intake) = Build();
        Register(registry, Valve, SensorCategory.Actuator);

        for (int i = 0; i < 20; i++)
        {
            registry.Ingest(
                new TelemetryIngestRequest(Valve, SensorCategory.Actuator, 0d, T0.AddSeconds(i)),
                T0.AddSeconds(i));
        }

        Assert.Equal(StreamPriority.Normal, intake.Classify(Packet(Valve, SensorCategory.Actuator, 1d)));
    }

    // An unregistered node is rejected during processing. It is not urgent, and it must not be
    // able to talk its way to the front of the queue.
    [Fact]
    public void AnUnknownDeviceIsRoutine()
    {
        (_, TelemetryIntake intake) = Build();

        Assert.Equal(
            StreamPriority.Normal,
            intake.Classify(Packet(Meter, SensorCategory.PowerConsumption, 9_999d)));
    }

    [Fact]
    public void AMalformedAddressIsRoutine()
    {
        (_, TelemetryIntake intake) = Build();

        Assert.Equal(
            StreamPriority.Normal,
            intake.Classify(Packet("not-a-mac", SensorCategory.PowerConsumption, 9_999d)));
    }

    [Fact]
    public void AcceptedPacketsAreCountedAndCanBeTakenBackOut()
    {
        (DeviceRegistry registry, TelemetryIntake intake) = Build();
        Register(registry, Probe, SensorCategory.Environmental);

        intake.Accept(Packet(Probe, SensorCategory.Environmental, 41d), T0);
        intake.Accept(Packet(Probe, SensorCategory.Environmental, 2d), T0);

        Assert.Equal(2, intake.Depth);

        // The dry reading was queued as critical, so it comes out first.
        Assert.True(intake.TryTake(T0, out QueuedItem<TelemetryIngestRequest> first));
        Assert.Equal(StreamPriority.Critical, first.Priority);
        Assert.Equal(2d, first.Item.Value);

        Assert.True(intake.TryTake(T0, out QueuedItem<TelemetryIngestRequest> second));
        Assert.Equal(41d, second.Item.Value);
        Assert.Equal(0, intake.Depth);
    }
}
