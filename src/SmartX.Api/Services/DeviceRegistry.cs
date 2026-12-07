using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using SmartX.Core.Analytics;
using SmartX.Core.Collections;
using SmartX.Core.Contracts;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Services;

// The gateway's live state: registered nodes, their readings, health and alerts. Nodes are
// keyed by MAC in a ConcurrentDictionary and each entry has its own lock, so packets from
// different nodes never wait on each other.
public sealed class DeviceRegistry
{
    // Readings kept per node, enough to fill a sparkline.
    public const int WindowSize = 60;

    public const int AlertLedgerCapacity = 200;
    public const int ActivityBuckets = 24;
    public const int StagingBatches = 32;

    private readonly ConcurrentDictionary<MacAddress, DeviceState> _devices = new();

    // Alerts shown to the operator, newest last.
    private readonly List<AlertEntry> _alerts = [];

    private readonly Lock _ledgerGate = new();
    private readonly Lock _activityGate = new();
    private readonly Lock _stagingGate = new();

    // Nodes whose values have moved since the last push. Used as a set; the value is ignored.
    // Keeping it means a broadcast only carries nodes that actually changed.
    private readonly ConcurrentDictionary<MacAddress, byte> _changed = new();

    // Alerts raised but not yet pushed to connected dashboards.
    private readonly ConcurrentQueue<AlertEntry> _pendingAlerts = new();

    private readonly TelemetryBatchBuffer<float> _staging = new(StagingBatches);
    private readonly List<TelemetryPacket<float>> _pendingBatch = [];

    private readonly Stopwatch _uptime = Stopwatch.StartNew();
    private readonly TimeSpan _disconnectAfter;

    private ZoneActivityGrid _activity = new(["unassigned"], ActivityBuckets);
    private long _totalPackets;
    private int _nextBatchSize = 8;
    private long _packetsAtLastRateSample;
    private long _lastRateSampleTicks = DateTimeOffset.UtcNow.UtcTicks;

    // Held as the bit pattern of a double so it can be read and written atomically. The sweep
    // writes it and dashboard reads take it, on different threads.
    private long _packetsPerSecondBits;

    public DeviceRegistry(TimeSpan disconnectAfter) => _disconnectAfter = disconnectAfter;

    public int Count => _devices.Count;

    public bool Contains(MacAddress address) => _devices.ContainsKey(address);

    // Registers a node, or reports that the address is taken. TryAdd settles the race where two
    // registrations for the same address arrive together.
    public bool TryRegister(
        SensorRegistrationRequest request,
        MacAddress address,
        bool isSimulated,
        out SensorProfileDto profile)
    {
        var state = new DeviceState(request, address, isSimulated, WindowSize, _disconnectAfter);

        if (!_devices.TryAdd(address, state))
        {
            profile = _devices[address].ToProfile();
            return false;
        }

        EnsureZone(request.Zone);

        // Registering is a change the dashboards need to hear about. Without this a node
        // uploaded from a device list would not appear until it sent its first packet.
        _changed[address] = 0;

        profile = state.ToProfile();
        return true;
    }

    public bool Remove(MacAddress address) => _devices.TryRemove(address, out _);

    public IReadOnlyList<SensorProfileDto> Profiles() =>
        [.. _devices.Values
            .Select(device => device.ToProfile())
            .OrderBy(p => p.Zone, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.NodeLabel, StringComparer.OrdinalIgnoreCase)];

    public SensorProfileDto? Profile(MacAddress address) =>
        _devices.TryGetValue(address, out DeviceState? state) ? state.ToProfile() : null;

    // Scores a reading against the node's baseline without adding it. The intake uses this to
    // decide a packet's priority before it is queued.
    public bool TryScore(MacAddress address, double value, out double zScore, out NodeHealth health)
    {
        if (!_devices.TryGetValue(address, out DeviceState? state))
        {
            zScore = 0d;
            health = NodeHealth.WarmingUp;
            return false;
        }

        lock (state.Gate)
        {
            zScore = state.Monitor.Baseline.ZScore(value);
            health = state.Monitor.Health;
        }

        return true;
    }

    // Everything the command stream needs about one node, in a single read.
    public DeviceLiveState? LiveState(MacAddress address)
    {
        if (!_devices.TryGetValue(address, out DeviceState? state))
        {
            return null;
        }

        lock (state.Gate)
        {
            return new DeviceLiveState(
                address.ToString(),
                state.Label,
                state.Zone,
                state.Placement,
                state.Category,
                state.Monitor.Health,
                state.Monitor.LastValue,
                state.Monitor.LastZScore,
                state.Monitor.LastSeenUtc);
        }
    }

    // Every node, as the command stream lists them.
    public IReadOnlyList<DeviceLiveState> LiveStates()
    {
        var states = new List<DeviceLiveState>(_devices.Count);

        foreach ((MacAddress address, DeviceState state) in _devices)
        {
            lock (state.Gate)
            {
                states.Add(new DeviceLiveState(
                    address.ToString(),
                    state.Label,
                    state.Zone,
                    state.Placement,
                    state.Category,
                    state.Monitor.Health,
                    state.Monitor.LastValue,
                    state.Monitor.LastZScore,
                    state.Monitor.LastSeenUtc));
            }
        }

        return states;
    }

    // Returns the error a device should be told about its packet, or null if it is fine. Runs
    // on the request thread, so a bad packet is refused straight away instead of dropped later.
    public string? Validate(TelemetryIngestRequest request) =>
        TryResolve(request, out _, out _, out string? error) ? null : error;

    // Finds the node a packet belongs to and confirms the packet suits it.
    //
    // Shared by Validate and Ingest so that what the intake accepts and what the processor
    // accepts cannot drift apart.
    private bool TryResolve(
        TelemetryIngestRequest request,
        out MacAddress address,
        [NotNullWhen(true)] out DeviceState? state,
        out string? error)
    {
        state = null;

        if (!MacAddress.TryParse(request.MacAddress, out address))
        {
            error = $"'{request.MacAddress}' is not a valid MAC address.";
            return false;
        }

        if (!_devices.TryGetValue(address, out state))
        {
            error = $"Device {address} is not registered. Register it before sending telemetry.";
            return false;
        }

        if (state.Category != request.Category)
        {
            error = $"Device {address} is registered as {state.Category.DisplayName()} " +
                    $"but the packet says {request.Category.DisplayName()}.";
            return false;
        }

        error = null;
        return true;
    }

    // Folds a packet into the node it came from, or returns why it was rejected.
    public string? Ingest(TelemetryIngestRequest request, DateTimeOffset nowUtc)
    {
        if (!TryResolve(request, out MacAddress address, out DeviceState? state, out string? rejection))
        {
            return rejection;
        }

        DateTimeOffset stamp = request.TimestampUtc ?? nowUtc;
        AlertEntry? raised = null;
        long sequence;

        lock (state.Gate)
        {
            sequence = ++state.Sequence;
            state.Window.Add(request.Value);

            if (state.Monitor.Observe(request.Value, stamp))
            {
                raised = state.BuildAlert(stamp);
            }
        }

        Interlocked.Increment(ref _totalPackets);
        RecordActivity(state.Zone);
        StageForBatchTransfer(address, state.Category, request.Value, stamp, sequence);
        _changed[address] = 0;

        if (raised is not null)
        {
            AppendAlert(raised);
        }

        return null;
    }

    // Marks nodes that have gone quiet as disconnected.
    public void Sweep(DateTimeOffset nowUtc)
    {
        foreach ((MacAddress address, DeviceState state) in _devices)
        {
            AlertEntry? raised = null;

            lock (state.Gate)
            {
                if (state.Monitor.Sweep(nowUtc))
                {
                    raised = state.BuildAlert(nowUtc);
                }
            }

            if (raised is not null)
            {
                // A node going quiet produces no packet, so this is the only place its
                // change of state can be picked up for broadcast.
                _changed[address] = 0;
                AppendAlert(raised);
            }
        }

        UpdateRate(nowUtc);
    }

    // Takes the nodes that have changed since the last call, and clears the set.
    public IReadOnlyList<NodeUpdate> DrainNodeUpdates()
    {
        if (_changed.IsEmpty)
        {
            return [];
        }

        var updates = new List<NodeUpdate>(_changed.Count);

        foreach (MacAddress address in _changed.Keys)
        {
            if (!_changed.TryRemove(address, out _) || !_devices.TryGetValue(address, out DeviceState? state))
            {
                continue;
            }

            lock (state.Gate)
            {
                updates.Add(state.ToUpdate());
            }
        }

        return updates;
    }

    // Takes the alerts raised since the last call.
    public IReadOnlyList<AlertEntry> DrainNewAlerts()
    {
        if (_pendingAlerts.IsEmpty)
        {
            return [];
        }

        var alerts = new List<AlertEntry>();

        while (_pendingAlerts.TryDequeue(out AlertEntry? alert))
        {
            alerts.Add(alert);
        }

        return alerts;
    }

    // The counters and activity grid, without the per-node detail.
    public (GatewayStatistics Statistics, IReadOnlyList<string> Zones, int[][] Grid) Vitals()
    {
        int healthy = 0, attention = 0, offline = 0, warming = 0;
        MeterReading totalLoad = MeterReading.Zero;

        foreach (DeviceState state in _devices.Values)
        {
            NodeHealth health;
            MeterReading? meter;

            lock (state.Gate)
            {
                health = state.Monitor.Health;
                meter = state.CurrentMeterReading();
            }

            switch (health)
            {
                case NodeHealth.Healthy: healthy++; break;
                case NodeHealth.Elevated or NodeHealth.Anomalous: attention++; break;
                case NodeHealth.Disconnected: offline++; break;
                default: warming++; break;
            }

            if (meter is { } reading)
            {
                totalLoad += reading;
            }
        }

        return BuildStatistics(_devices.Count, healthy, attention, offline, warming, totalLoad);
    }

    public bool AcknowledgeAlert(Guid id)
    {
        lock (_ledgerGate)
        {
            int index = _alerts.FindIndex(a => a.Id == id);

            if (index < 0)
            {
                return false;
            }

            _alerts[index] = _alerts[index] with { Acknowledged = true };
            return true;
        }
    }

    public int ClearAcknowledgedAlerts()
    {
        lock (_ledgerGate)
        {
            return _alerts.RemoveAll(a => a.Acknowledged);
        }
    }

    public bool AddAttachment(MacAddress address, AttachmentDescriptor descriptor)
    {
        if (!_devices.TryGetValue(address, out DeviceState? state))
        {
            return false;
        }

        lock (state.Gate)
        {
            state.Attachments.Add(descriptor);
        }

        return true;
    }

    public IReadOnlyList<AttachmentDescriptor> Attachments(MacAddress address)
    {
        if (!_devices.TryGetValue(address, out DeviceState? state))
        {
            return [];
        }

        lock (state.Gate)
        {
            return [.. state.Attachments.OrderByDescending(a => a.UploadedUtc)];
        }
    }

    public AttachmentDescriptor? FindAttachment(Guid id)
    {
        foreach (DeviceState state in _devices.Values)
        {
            lock (state.Gate)
            {
                AttachmentDescriptor? match = state.Attachments.FirstOrDefault(a => a.Id == id);

                if (match is not null)
                {
                    return match;
                }
            }
        }

        return null;
    }

    public FleetSnapshot Snapshot(DateTimeOffset nowUtc)
    {
        var nodes = new List<NodeSnapshot>(_devices.Count);

        // Running total of every live power meter, combined with MeterReading's +
        // operator so the dashboard can show the whole site's draw as one figure.
        MeterReading totalLoad = MeterReading.Zero;

        // The window is copied into a buffer owned by this loop, so each device's lock is
        // held only for a field read and a memcpy. Building the record and rounding the
        // numbers happens outside the lock, where it cannot delay ingestion.
        var window = new double[WindowSize];

        foreach (DeviceState state in _devices.Values)
        {
            DeviceReadout readout;

            lock (state.Gate)
            {
                readout = state.Capture(window);
            }

            nodes.Add(state.ToSnapshot(readout, window.AsSpan(0, readout.WindowLength).ToArray()));

            if (readout.Meter is { } reading)
            {
                totalLoad += reading;
            }
        }

        nodes.Sort(static (left, right) =>
        {
            int byZone = string.Compare(left.Zone, right.Zone, StringComparison.OrdinalIgnoreCase);
            return byZone != 0
                ? byZone
                : string.Compare(left.NodeLabel, right.NodeLabel, StringComparison.OrdinalIgnoreCase);
        });

        AlertEntry[] alerts;
        lock (_ledgerGate)
        {
            alerts = [.. _alerts.AsEnumerable().Reverse().Take(40)];
        }

        (GatewayStatistics statistics, IReadOnlyList<string> zones, int[][] grid) = BuildStatistics(
            registeredNodes: nodes.Count,
            healthy: nodes.Count(n => n.Health == NodeHealth.Healthy),
            attention: nodes.Count(n => n.Health is NodeHealth.Anomalous or NodeHealth.Elevated),
            offline: nodes.Count(n => n.Health == NodeHealth.Disconnected),
            warming: nodes.Count(n => n.Health == NodeHealth.WarmingUp),
            totalLoad: totalLoad);

        return new FleetSnapshot(nodes, alerts, statistics, zones, grid, nowUtc);
    }

    // Moves the staged jagged batches into a List, and returns it.
    public List<TelemetryPacket<float>> FlushStagedBatches()
    {
        lock (_stagingGate)
        {
            return _staging.Flush();
        }
    }

    public void AdvanceActivityWindow()
    {
        lock (_activityGate)
        {
            _activity.ShiftLeft();
        }
    }

    // The gateway-wide figures shared by Vitals and Snapshot. Each caller counts node states
    // from its own pass over the devices; the activity grid and the staging counters are read
    // here, each under its own lock.
    private (GatewayStatistics Statistics, IReadOnlyList<string> Zones, int[][] Grid) BuildStatistics(
        int registeredNodes,
        int healthy,
        int attention,
        int offline,
        int warming,
        MeterReading totalLoad)
    {
        int[][] grid;
        IReadOnlyList<string> zones;
        lock (_activityGate)
        {
            grid = _activity.ToRows();
            zones = _activity.ZoneNames;
        }

        int stagedBatches, stagedPackets, rectangularSlots;
        lock (_stagingGate)
        {
            stagedBatches = _staging.BatchCount;
            stagedPackets = _staging.StagedPackets;
            rectangularSlots = _staging.RectangularEquivalentSlots();
        }

        var statistics = new GatewayStatistics(
            RegisteredNodes: registeredNodes,
            HealthyNodes: healthy,
            AnomalousNodes: attention,
            DisconnectedNodes: offline,
            WarmingUpNodes: warming,
            TotalPacketsIngested: Interlocked.Read(ref _totalPackets),
            PacketsPerSecond: Math.Round(PacketsPerSecond, 1),
            StagedBatches: stagedBatches,
            StagedPackets: stagedPackets,
            JaggedSlots: stagedPackets,
            RectangularSlots: rectangularSlots,
            TotalPowerWatts: Math.Round(totalLoad.Watts, 1),
            PowerMeterCount: totalLoad.ContributingMeters,
            UptimeSeconds: Math.Round(_uptime.Elapsed.TotalSeconds, 1));

        return (statistics, zones, grid);
    }

    private void StageForBatchTransfer(
        MacAddress address,
        SensorCategory category,
        double value,
        DateTimeOffset stamp,
        long sequence)
    {
        var packet = new TelemetryPacket<float>(address, category, (float)value, sequence, stamp);

        lock (_stagingGate)
        {
            _pendingBatch.Add(packet);

            if (_pendingBatch.Count < _nextBatchSize)
            {
                return;
            }

            if (!_staging.TryStage(CollectionsMarshal.AsSpan(_pendingBatch)))
            {
                _staging.Flush();
                _staging.TryStage(CollectionsMarshal.AsSpan(_pendingBatch));
            }

            _pendingBatch.Clear();

            // Batch sizes vary, as they would with nodes on different reporting
            // intervals. That is what the jagged layout is for.
            _nextBatchSize = Random.Shared.Next(4, 24);
        }
    }

    private void AppendAlert(AlertEntry entry)
    {
        _pendingAlerts.Enqueue(entry);

        lock (_ledgerGate)
        {
            _alerts.Add(entry);

            // Keep only the latest alerts so the list does not grow indefinitely.
            if (_alerts.Count > AlertLedgerCapacity)
            {
                _alerts.RemoveRange(0, _alerts.Count - AlertLedgerCapacity);
            }
        }
    }

    private void RecordActivity(string zone)
    {
        lock (_activityGate)
        {
            _activity.TryRecord(zone, ActivityBuckets - 1);
        }
    }

    // Rebuilds the grid with an extra row when a new zone appears, keeping existing counts.
    private void EnsureZone(string zone)
    {
        lock (_activityGate)
        {
            if (_activity.ZoneNames.Contains(zone, StringComparer.OrdinalIgnoreCase))
            {
                return;
            }

            List<string> zones = [.. _activity.ZoneNames.Where(z => z != "unassigned"), zone];
            var replacement = new ZoneActivityGrid(zones, ActivityBuckets);

            int[][] previous = _activity.ToRows();
            for (int row = 0; row < previous.Length && row < replacement.ZoneCount; row++)
            {
                for (int bucket = 0; bucket < previous[row].Length; bucket++)
                {
                    replacement.SetCount(row, bucket, previous[row][bucket]);
                }
            }

            _activity = replacement;
        }
    }

    private void UpdateRate(DateTimeOffset nowUtc)
    {
        long lastTicks = Interlocked.Read(ref _lastRateSampleTicks);
        double elapsed = (nowUtc.UtcTicks - lastTicks) / (double)TimeSpan.TicksPerSecond;

        if (elapsed < 1d)
        {
            return;
        }

        long total = Interlocked.Read(ref _totalPackets);
        double rate = (total - _packetsAtLastRateSample) / elapsed;

        Interlocked.Exchange(ref _packetsPerSecondBits, BitConverter.DoubleToInt64Bits(rate));
        _packetsAtLastRateSample = total;
        Interlocked.Exchange(ref _lastRateSampleTicks, nowUtc.UtcTicks);
    }

    private double PacketsPerSecond =>
        BitConverter.Int64BitsToDouble(Interlocked.Read(ref _packetsPerSecondBits));

    // A device's current values, copied out under its lock so the record can be built
    // afterwards without holding it.
    private readonly record struct DeviceReadout(
        NodeHealth Health,
        double LastValue,
        double ZScore,
        double Mean,
        double StandardDeviation,
        long SampleCount,
        DateTimeOffset? LastSeenUtc,
        int WindowLength,
        MeterReading? Meter);

    // Everything held about one node.
    private sealed class DeviceState
    {
        private readonly SensorRegistrationRequest _request;
        private readonly MacAddress _address;
        private readonly bool _isSimulated;
        private readonly DateTimeOffset _registeredUtc = DateTimeOffset.UtcNow;

        public DeviceState(
            SensorRegistrationRequest request,
            MacAddress address,
            bool isSimulated,
            int windowSize,
            TimeSpan disconnectAfter)
        {
            _request = request;
            _address = address;
            _isSimulated = isSimulated;
            Window = new RingBuffer<double>(windowSize);

            Monitor = new NodeHealthMonitor(
                disconnectAfter,
                scoreDeviations: request.Category != SensorCategory.Actuator);
        }

        // Guards the state below. The dictionary only protects the map.
        public Lock Gate { get; } = new();

        public RingBuffer<double> Window { get; }

        public NodeHealthMonitor Monitor { get; }

        public List<AttachmentDescriptor> Attachments { get; } = [];

        public long Sequence { get; set; }

        public SensorCategory Category => _request.Category;

        public string Zone => _request.Zone;

        public string Label => _request.NodeLabel;

        public string Placement => string.IsNullOrWhiteSpace(_request.SubZone)
            ? $"{_request.Facility} / {_request.Zone}"
            : $"{_request.Facility} / {_request.Zone} / {_request.SubZone}";

        // Copies everything the dashboard needs out of this device. Must be called with Gate
        // held; it does no allocation so the lock is released quickly.
        public DeviceReadout Capture(double[] windowBuffer)
        {
            Window.CopyTo(windowBuffer);

            MeterReading? meter =
                Category == SensorCategory.PowerConsumption
                && Monitor.Health != NodeHealth.Disconnected
                && Monitor.LastSeenUtc is { } lastSeen
                    ? new MeterReading(Monitor.LastValue, lastSeen)
                    : null;

            return new DeviceReadout(
                Monitor.Health,
                Monitor.LastValue,
                Monitor.LastZScore,
                Monitor.Baseline.Mean,
                Monitor.Baseline.StandardDeviation,
                Monitor.Baseline.Count,
                Monitor.LastSeenUtc,
                Window.Count,
                meter);
        }

        // Current draw, or null if this is not a live power meter. Needs the lock.
        public MeterReading? CurrentMeterReading() =>
            Category == SensorCategory.PowerConsumption
            && Monitor.Health != NodeHealth.Disconnected
            && Monitor.LastSeenUtc is { } lastSeen
                ? new MeterReading(Monitor.LastValue, lastSeen)
                : null;

        // The compact form pushed over SignalR. Needs the lock.
        public NodeUpdate ToUpdate() => new(
            _address.ToString(),
            Monitor.Health,
            Monitor.LastValue,
            Math.Round(Monitor.LastZScore, 2),
            Math.Round(Monitor.Baseline.Mean, 2),
            Math.Round(Monitor.Baseline.StandardDeviation, 3),
            Monitor.Baseline.Count,
            Monitor.LastSeenUtc);

        public SensorProfileDto ToProfile() => new(
            _address.ToString(),
            _request.Facility,
            _request.Zone,
            _request.SubZone,
            _request.NodeLabel,
            _request.Category,
            _request.Category.DisplayName(),
            _request.Category.Unit(),
            _request.ReportingIntervalMs,
            _registeredUtc,
            _isSimulated,
            Attachments.Count);

        // Builds the wire record from a readout. Safe to call without the lock.
        public NodeSnapshot ToSnapshot(DeviceReadout readout, IReadOnlyList<double> window) => new(
            _address.ToString(),
            _request.NodeLabel,
            Placement,
            _request.Zone,
            _request.Category,
            _request.Category.Unit(),
            readout.Health,
            readout.LastValue,
            Math.Round(readout.ZScore, 2),
            Math.Round(readout.Mean, 2),
            Math.Round(readout.StandardDeviation, 3),
            readout.SampleCount,
            readout.LastSeenUtc,
            window);

        public AlertEntry BuildAlert(DateTimeOffset raisedUtc) => new(
            Guid.NewGuid(),
            _address.ToString(),
            _request.NodeLabel,
            Placement,
            Monitor.Health,
            DescribeTransition(),
            Math.Round(Monitor.LastZScore, 2),
            raisedUtc,
            Acknowledged: false);

        // Formatted with the invariant culture so the JSON reads the same wherever the
        // gateway runs; the client formats anything it renders itself.
        private string DescribeTransition() => Monitor.Health switch
        {
            NodeHealth.Anomalous => string.Create(CultureInfo.InvariantCulture,
                $"Reading of {Monitor.LastValue:N2}{_request.Category.Unit()} is " +
                $"{Math.Abs(Monitor.LastZScore):N1} sigma from its normal " +
                $"{Monitor.Baseline.Mean:N2}{_request.Category.Unit()}."),
            NodeHealth.Elevated => string.Create(CultureInfo.InvariantCulture,
                $"Reading of {Monitor.LastValue:N2}{_request.Category.Unit()} is drifting outside its normal range."),
            NodeHealth.Disconnected => "No telemetry received within the expected window.",
            NodeHealth.Healthy => "Back within its normal range.",
            _ => "Baseline is still warming up.",
        };
    }
}
