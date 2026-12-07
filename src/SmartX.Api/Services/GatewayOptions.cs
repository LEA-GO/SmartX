using System.Security.Cryptography;

namespace SmartX.Api.Services;

public sealed class GatewayOptions
{
    public const string SectionName = "Gateway";

    // Where attachments and the development key are stored.
    public string DataDirectory { get; set; } = "data";

    // Base64 key for attachment encryption. Generated on first run if empty.
    public string? MasterKeyBase64 { get; set; }

    public int DisconnectAfterSeconds { get; set; } = 12;

    public bool EnableSimulator { get; set; } = true;

    public int SimulatedNodeCount { get; set; } = 24;

    public int SimulatorTickMs { get; set; } = 250;

    // How long a console session survives without a request.
    public int SessionIdleMinutes { get; set; } = 30;

    // Whether to replay a short history of past incidents into the suggestion engine at
    // start-up, so the command stream has something to suggest before anyone has worked a shift
    // on it. Turn it off for a gateway that should only learn from its own operators.
    public bool SeedSuggestionHistory { get; set; } = true;

    // Where operators are authenticated. The gateway holds no accounts of its own.
    public FirebaseOptions Firebase { get; set; } = new();

    // The key a node presents to publish telemetry. Generated on startup when none is
    // configured, which is enough for the built-in simulator; a real device would be given a
    // configured one.
    public string DeviceKey { get; set; } = string.Empty;

    public byte[] MasterKey { get; private set; } = [];

    // Loads the encryption key, or generates one into the data directory so a fresh clone runs
    // without setup. A real deployment would keep it in a key store instead.
    public void ResolveMasterKey(ILogger logger)
    {
        Directory.CreateDirectory(DataDirectory);

        if (!string.IsNullOrWhiteSpace(MasterKeyBase64))
        {
            MasterKey = Convert.FromBase64String(MasterKeyBase64);

            if (MasterKey.Length < 32)
            {
                throw new InvalidOperationException("Gateway:MasterKeyBase64 must decode to at least 32 bytes.");
            }

            logger.LogInformation("Attachment encryption is using the configured key.");
            return;
        }

        string keyPath = Path.Combine(DataDirectory, "gateway.key");

        if (File.Exists(keyPath))
        {
            MasterKey = Convert.FromBase64String(File.ReadAllText(keyPath).Trim());
            logger.LogInformation("Attachment encryption is using the key at {KeyPath}.", keyPath);
            return;
        }

        MasterKey = RandomNumberGenerator.GetBytes(32);
        File.WriteAllText(keyPath, Convert.ToBase64String(MasterKey));

        logger.LogWarning("No key was configured, so one was generated at {KeyPath}.", keyPath);
    }

    // Generates a device key when none is configured, so the simulator works on a fresh clone.
    // It is never written to disk, because it only has to last as long as the process.
    public void ResolveDeviceKey(ILogger logger)
    {
        if (!string.IsNullOrWhiteSpace(DeviceKey))
        {
            logger.LogInformation("Devices will authenticate with the configured key.");
            return;
        }

        DeviceKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        logger.LogInformation("No device key was configured, so one was generated for this run.");
    }
}

// The Firebase project operators are authenticated against. The web API key identifies the
// project rather than granting access to it, so it belongs in configuration; the service
// account key, which would grant access, is not used and is not needed here.
public sealed class FirebaseOptions
{
    public string ProjectId { get; set; } = string.Empty;

    public string ApiKey { get; set; } = string.Empty;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ProjectId) && !string.IsNullOrWhiteSpace(ApiKey);
}
