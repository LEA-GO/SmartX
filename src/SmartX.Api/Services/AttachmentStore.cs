using System.Buffers;
using System.Security.Cryptography;
using SmartX.Core.Contracts;
using SmartX.Core.Security;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Services;

// Stores device config files, photos and logs, encrypted on disk.
// Files are written under a server-generated GUID, never under the name the client sent, so a
// name like appsettings.json cannot escape the store. The original name is kept in the
// descriptor for display only.
public sealed class AttachmentStore
{
    public const long MaxAttachmentBytes = 256L * 1024 * 1024;

    private static readonly SearchValues<char> InvalidNameChars =
        SearchValues.Create(Path.GetInvalidFileNameChars());

    private readonly string _root;
    private readonly StreamingFileCipher _cipher;
    private readonly ILogger<AttachmentStore> _logger;

    public AttachmentStore(GatewayOptions options, ILogger<AttachmentStore> logger)
    {
        _logger = logger;
        _root = Path.Combine(options.DataDirectory, "attachments");
        Directory.CreateDirectory(_root);
        _cipher = new StreamingFileCipher(options.MasterKey);
    }

    // Streams one uploaded part straight into encrypted storage.
    public async Task<AttachmentDescriptor> SaveAsync(
        MacAddress address,
        string fileName,
        string contentType,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        Guid id = Guid.NewGuid();
        string path = PathFor(id);

        try
        {
            var file = new FileStream(
                path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 81_920, useAsync: true);

            EncryptionResult result;
            await using (file.ConfigureAwait(false))
            {
                result = await _cipher.EncryptAsync(body, file, cancellationToken).ConfigureAwait(false);
            }

            _logger.LogInformation(
                "Stored attachment {AttachmentId} for {Device} ({Bytes} bytes).",
                id, address, result.PlaintextBytes);

            return new AttachmentDescriptor(
                id,
                address.ToString(),
                SanitiseDisplayName(fileName),
                string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
                result.PlaintextBytes,
                result.Sha256,
                DateTimeOffset.UtcNow,
                Encrypted: true);
        }
        catch
        {
            // A half-written file would fail its integrity check later and look like
            // tampering rather than a failed upload.
            TryDelete(path);
            throw;
        }
    }

    public async Task OpenAsync(Guid id, Stream destination, CancellationToken cancellationToken = default)
    {
        string path = PathFor(id);

        if (!File.Exists(path))
        {
            throw new FileNotFoundException("The attachment is no longer stored on this gateway.", path);
        }

        var file = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 81_920, useAsync: true);

        await using (file.ConfigureAwait(false))
        {
            await _cipher.DecryptAsync(file, destination, cancellationToken).ConfigureAwait(false);
        }
    }

    public bool Delete(Guid id) => TryDelete(PathFor(id));

    private string PathFor(Guid id) => Path.Combine(_root, $"{id:N}.sxe");

    private static bool TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }
        }
        catch (IOException)
        {
        }

        return false;
    }

    // Cleans up the client-supplied name for display. The name never reaches the file system,
    // so this is about presentation rather than path safety.
    private static string SanitiseDisplayName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return "attachment";
        }

        string name = fileName.Replace('\\', '/');
        int lastSlash = name.LastIndexOf('/');

        if (lastSlash >= 0)
        {
            name = name[(lastSlash + 1)..];
        }

        Span<char> buffer = stackalloc char[Math.Min(name.Length, 128)];
        int written = 0;

        foreach (char c in name)
        {
            if (written == buffer.Length)
            {
                break;
            }

            buffer[written++] = char.IsControl(c) || InvalidNameChars.Contains(c) ? '_' : c;
        }

        string cleaned = new string(buffer[..written]).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "attachment" : cleaned;
    }
}
