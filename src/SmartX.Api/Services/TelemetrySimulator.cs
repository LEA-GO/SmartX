using System.Collections.Concurrent;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using SmartX.Api.Security;
using SmartX.Core.Commands;
using SmartX.Core.Contracts;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Services;

// Registers mock nodes and keeps them publishing. It posts to the gateway's own endpoints, so
// its readings go through the same validation as a real device's.
public sealed class TelemetrySimulator : BackgroundService
{
    private static readonly string[] Facilities = ["Bloubergstrand Farm", "Century City Grid"];

    private static readonly string[] Zones =
        ["Greenhouse 1", "Greenhouse 2", "Pump Room", "Substation A", "Cold Store"];

    private static readonly string?[] SubZones = ["Bay A", "Bay B", "Rack 1", "Rack 2", null];

    private readonly GatewayOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly IServer _server;
    private readonly ILogger<TelemetrySimulator> _logger;
    private readonly CommandDispatcher _commands;
    private readonly DeviceRegistry _registry;
    private readonly List<SimulatedNode> _nodes = [];

    // The same nodes keyed by address, so a command for one device is applied with a lookup
    // instead of a walk over the fleet. Concurrent because commands arrive on request threads
    // while the publish loop is reading.
    private readonly ConcurrentDictionary<MacAddress, SimulatedNode> _byAddress = new();

    public TelemetrySimulator(
        GatewayOptions options,
        IHttpClientFactory httpClientFactory,
        IHostApplicationLifetime lifetime,
        IServer server,
        CommandDispatcher commands,
        DeviceRegistry registry,
        ILogger<TelemetrySimulator> logger)
    {
        _options = options;
        _httpClientFactory = httpClientFactory;
        _lifetime = lifetime;
        _server = server;
        _commands = commands;
        _registry = registry;
        _logger = logger;

        // A real node would be told over the network. These are told directly, which is
        // what makes a valve an operator is holding open actually report as open rather
        // than the dashboard simply claiming it.
        _commands.OverrideChanged += OnOverrideChanged;
    }

    public override void Dispose()
    {
        _commands.OverrideChanged -= OnOverrideChanged;
        base.Dispose();
    }

    private void OnOverrideChanged(MacAddress address, DeviceOverride state)
    {
        if (_byAddress.TryGetValue(address, out SimulatedNode? node))
        {
            node.SetOverride(state.ValveOpen);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.EnableSimulator)
        {
            _logger.LogInformation("Telemetry simulator is disabled.");
            return;
        }

        await WaitForStartupAsync(stoppingToken).ConfigureAwait(false);

        Uri? baseAddress = ResolveBaseAddress();

        if (baseAddress is null)
        {
            _logger.LogError("Could not work out the gateway's own address, so the simulator will not run.");
            return;
        }

        // One client for the life of the service, from the factory so its connections
        // are pooled rather than leaked.
        HttpClient client = _httpClientFactory.CreateClient(nameof(TelemetrySimulator));
        client.BaseAddress = baseAddress;

        // The simulated nodes stand in for real devices, so they authenticate the way a
        // device does rather than borrowing an operator's session.
        client.DefaultRequestHeaders.Add(
            GatewayAuthenticationHandler.DeviceKeyHeaderName,
            _options.DeviceKey);

        _logger.LogInformation("Simulator publishing to {BaseAddress}.", baseAddress);

        await RegisterFleetAsync(client, stoppingToken).ConfigureAwait(false);
        await PublishLoopAsync(client, stoppingToken).ConfigureAwait(false);
    }

    private async Task WaitForStartupAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration registration = _lifetime.ApplicationStarted.Register(() => started.TrySetResult());

        if (_lifetime.ApplicationStarted.IsCancellationRequested)
        {
            started.TrySetResult();
        }

        using CancellationTokenRegistration abort =
            stoppingToken.Register(() => started.TrySetCanceled(stoppingToken));

        try
        {
            await started.Task.ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMilliseconds(400), stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private Uri? ResolveBaseAddress()
    {
        IServerAddressesFeature? feature = _server.Features.Get<IServerAddressesFeature>();

        string? address = feature?.Addresses
            .OrderBy(a => a.StartsWith("https", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .FirstOrDefault();

        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        // Kestrel reports wildcard bindings as [::] or 0.0.0.0, neither of which can be
        // dialled, so they become loopback.
        address = address
            .Replace("[::]", "localhost", StringComparison.Ordinal)
            .Replace("0.0.0.0", "localhost", StringComparison.Ordinal);

        return Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) ? uri : null;
    }

    private async Task RegisterFleetAsync(HttpClient client, CancellationToken stoppingToken)
    {
        var random = new Random(20260902);

        for (int i = 0; i < _options.SimulatedNodeCount; i++)
        {
            SensorCategory category = (SensorCategory)(i % 3);

            // 0x02 on the first octet marks a locally administered address, which keeps
            // simulated nodes apart from real hardware. The multicast bit stays clear so
            // they pass registration.
            byte[] octets = [0x02, 0xCF, 0x12, (byte)(i >> 8), (byte)(i & 0xFF), (byte)random.Next(1, 255)];

            MacAddress address = MacAddress.FromOctets(octets);

            var request = new SensorRegistrationRequest(
                address.ToString(),
                Facilities[i % Facilities.Length],
                Zones[i % Zones.Length],
                SubZones[i % SubZones.Length],
                $"{ShortLabel(category)}-{i + 1:D2}",
                category,
                _options.SimulatorTickMs * 2);

            try
            {
                HttpResponseMessage response = await client
                    .PostAsJsonAsync("api/sensors?simulated=true", request, stoppingToken)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Simulated node {Address} was rejected with {Status}.", address, response.StatusCode);
                    continue;
                }
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, "Could not register simulated node {Address}.", address);
                continue;
            }

            var node = new SimulatedNode(address, category, random);

            _nodes.Add(node);
            _byAddress[address] = node;
        }

        _logger.LogInformation("Simulator registered {Count} nodes.", _nodes.Count);
    }

    // Registered, flagged simulated, and not already being driven by this loop.
    private void Adopt(Random random)
    {
        foreach (SensorProfileDto profile in _registry.Profiles())
        {
            if (!profile.IsSimulated
                || !MacAddress.TryParse(profile.MacAddress, out MacAddress address)
                || _byAddress.ContainsKey(address))
            {
                continue;
            }

            var node = new SimulatedNode(address, profile.Category, random);

            _nodes.Add(node);
            _byAddress[address] = node;

            _logger.LogInformation("Simulator picked up {Label} ({Address}).", profile.NodeLabel, address);
        }
    }

    private async Task PublishLoopAsync(HttpClient client, CancellationToken stoppingToken)
    {
        var random = new Random(70312);
        using var ticker = new PeriodicTimer(TimeSpan.FromMilliseconds(_options.SimulatorTickMs));
        long tick = 0;

        while (await ticker.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            tick++;

            // Pick up anything registered since the last sweep, so devices uploaded from a
            // list or added on the registration form start reporting instead of sitting in
            // the grid as a row that never moves.
            if (tick % 20 == 0)
            {
                Adopt(random);
            }

            // Push a node into a fault and take another off the air now and then, so the
            // dashboard always has an anomaly and a dropout to show.
            if (tick % 40 == 0 && _nodes.Count > 0)
            {
                _nodes[random.Next(_nodes.Count)].BeginAnomaly(random.Next(10, 25));
            }

            if (tick % 90 == 0 && _nodes.Count > 1)
            {
                // Long enough to pass DisconnectAfterSeconds, or no node ever shows as
                // offline and the fault set never sees a disconnection.
                _nodes[random.Next(_nodes.Count)].BeginSilence(random.Next(56, 100));
            }

            var batch = new List<TelemetryIngestRequest>(_nodes.Count);
            DateTimeOffset now = DateTimeOffset.UtcNow;

            foreach (SimulatedNode node in _nodes)
            {
                if (node.TryNextReading(tick, out double value))
                {
                    batch.Add(new TelemetryIngestRequest(node.Address.ToString(), node.Category, value, now));
                }
            }

            if (batch.Count == 0)
            {
                continue;
            }

            try
            {
                await client.PostAsJsonAsync("api/telemetry/batch", batch, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning(ex, "A simulated telemetry batch could not be delivered.");
            }
        }
    }

    private static string ShortLabel(SensorCategory category) => category switch
    {
        SensorCategory.Environmental => "SOIL",
        SensorCategory.PowerConsumption => "MTR",
        SensorCategory.Actuator => "VALVE",
        _ => "NODE",
    };

    // One mock device with its own baseline, drift and fault schedule.
    private sealed class SimulatedNode
    {
        private readonly Random _random;
        private readonly double _baseline;
        private readonly double _amplitude;
        private readonly double _noise;
        private readonly double _phase;

        private int _anomalyTicksRemaining;
        private int _silentTicksRemaining;
        private bool _valveOpen;

        // 0 = the node decides for itself, 1 = an operator is holding it open, 2 = holding it
        // shut. Kept as an int because it is written on a request thread and read on the
        // publish loop, and a nullable bool is two fields rather than one atomic write.
        private int _override;

        public SimulatedNode(MacAddress address, SensorCategory category, Random random)
        {
            Address = address;
            Category = category;
            _random = random;
            _phase = random.NextDouble() * Math.Tau;

            (_baseline, _amplitude, _noise) = category switch
            {
                SensorCategory.Environmental => (random.Next(28, 52) + random.NextDouble(), 4.0d, 0.35d),
                SensorCategory.PowerConsumption => (random.Next(900, 2600), 120d, 8d),
                _ => (0d, 0d, 0d),
            };
        }

        public MacAddress Address { get; }

        public SensorCategory Category { get; }

        public void BeginAnomaly(int ticks) => _anomalyTicksRemaining = Math.Max(_anomalyTicksRemaining, ticks);

        public void BeginSilence(int ticks) => _silentTicksRemaining = Math.Max(_silentTicksRemaining, ticks);

        // Takes an operator's override, or gives the node back to itself with null.
        public void SetOverride(bool? valveOpen) => Volatile.Write(ref _override, valveOpen switch
        {
            true => 1,
            false => 2,
            null => 0,
        });

        private bool? HeldState => Volatile.Read(ref _override) switch
        {
            1 => true,
            2 => false,
            _ => null,
        };

        // Returns false while the node is off the air.
        public bool TryNextReading(long tick, out double value)
        {
            if (_silentTicksRemaining > 0)
            {
                _silentTicksRemaining--;
                value = 0d;
                return false;
            }

            if (Category == SensorCategory.Actuator)
            {
                // An override wins over the node's own schedule until it is released, which
                // is the whole point of a manual override.
                if (HeldState is { } held)
                {
                    _valveOpen = held;
                    value = held ? 1d : 0d;
                    return true;
                }

                if (_random.NextDouble() < 0.04d)
                {
                    _valveOpen = !_valveOpen;
                }

                value = _valveOpen ? 1d : 0d;
                return true;
            }

            value = _baseline + (_amplitude * Math.Sin((tick / 120d) + _phase)) + (Gaussian() * _noise);

            if (_anomalyTicksRemaining > 0)
            {
                _anomalyTicksRemaining--;

                // Offset well outside the node's normal spread, scaled from its own
                // noise so the fault is proportionate whatever the baseline.
                value += (_noise * 12d) + (_amplitude * 1.5d);
            }

            value = Math.Round(value, 3);
            return true;
        }

        // Box-Muller, so the noise is normally distributed and the z-scores mean something.
        private double Gaussian()
        {
            double u1 = 1d - _random.NextDouble();
            double u2 = _random.NextDouble();
            return Math.Sqrt(-2d * Math.Log(u1)) * Math.Sin(Math.Tau * u2);
        }
    }
}
