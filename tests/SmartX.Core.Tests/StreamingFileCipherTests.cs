using System.Security.Cryptography;
using System.Text;
using SmartX.Core.Security;

namespace SmartX.Core.Tests;

public sealed class StreamingFileCipherTests
{
    private static StreamingFileCipher NewCipher(byte fill = 0x5A)
    {
        Span<byte> key = stackalloc byte[32];
        key.Fill(fill);
        return new StreamingFileCipher(key);
    }

    private static async Task<byte[]> EncryptAsync(StreamingFileCipher cipher, byte[] plaintext)
    {
        using var source = new MemoryStream(plaintext);
        using var encrypted = new MemoryStream();
        await cipher.EncryptAsync(source, encrypted);
        return encrypted.ToArray();
    }

    private static async Task<byte[]> DecryptAsync(StreamingFileCipher cipher, byte[] container)
    {
        using var source = new MemoryStream(container);
        using var plain = new MemoryStream();
        await cipher.DecryptAsync(source, plain);
        return plain.ToArray();
    }

    [Fact]
    public void Constructor_RejectsAShortMasterKey()
    {
        Assert.Throws<ArgumentException>(() => new StreamingFileCipher(new byte[16]));
    }

    // Sizes chosen to straddle the 16-byte AES block and the 80 KB copy buffer, so partial
    // final blocks and multi-chunk streaming are both exercised.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(1024)]
    [InlineData(81_920)]
    [InlineData(200_000)]
    public async Task RoundTrip_RestoresTheExactPlaintext(int length)
    {
        StreamingFileCipher cipher = NewCipher();

        var plaintext = new byte[length];
        Random.Shared.NextBytes(plaintext);

        byte[] container = await EncryptAsync(cipher, plaintext);
        byte[] restored = await DecryptAsync(cipher, container);

        Assert.Equal(plaintext, restored);
    }

    [Fact]
    public async Task RoundTrip_RestoresTextContent()
    {
        StreamingFileCipher cipher = NewCipher();
        byte[] plaintext = Encoding.UTF8.GetBytes(
            "node=probe-7\nzone=Sub-Zone B\ninterval_ms=250\n");

        byte[] restored = await DecryptAsync(cipher, await EncryptAsync(cipher, plaintext));

        Assert.Equal(
            "node=probe-7\nzone=Sub-Zone B\ninterval_ms=250\n",
            Encoding.UTF8.GetString(restored));
    }

    [Fact]
    public async Task Encrypt_ReportsPlaintextSizeAndHash()
    {
        StreamingFileCipher cipher = NewCipher();
        byte[] plaintext = Encoding.UTF8.GetBytes("smart-x");

        using var source = new MemoryStream(plaintext);
        using var encrypted = new MemoryStream();
        EncryptionResult result = await cipher.EncryptAsync(source, encrypted);

        Assert.Equal(plaintext.Length, result.PlaintextBytes);
        Assert.Equal(encrypted.Length, result.CiphertextBytes);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(plaintext)).ToLowerInvariant(),
            result.Sha256);
    }

    // The container must not contain the plaintext anywhere in it.
    [Fact]
    public async Task Container_DoesNotLeakThePlaintext()
    {
        StreamingFileCipher cipher = NewCipher();
        byte[] secret = Encoding.UTF8.GetBytes("SUPER-SECRET-CALIBRATION-CONSTANT");

        byte[] container = await EncryptAsync(cipher, secret);

        Assert.DoesNotContain(
            Encoding.UTF8.GetString(secret),
            Encoding.Latin1.GetString(container),
            StringComparison.Ordinal);
    }

    // A random IV per file means the same plaintext never produces the same container.
    [Fact]
    public async Task SamePlaintext_ProducesDifferentContainers()
    {
        StreamingFileCipher cipher = NewCipher();
        byte[] plaintext = Encoding.UTF8.GetBytes("identical content");

        byte[] first = await EncryptAsync(cipher, plaintext);
        byte[] second = await EncryptAsync(cipher, plaintext);

        Assert.NotEqual(first, second);
        Assert.Equal(await DecryptAsync(cipher, first), await DecryptAsync(cipher, second));
    }

    // The authentication guarantee: flipping a single ciphertext bit must be detected and must
    // produce no plaintext at all, rather than silently corrupted output.
    [Fact]
    public async Task TamperedCiphertext_IsRejected()
    {
        StreamingFileCipher cipher = NewCipher();
        byte[] container = await EncryptAsync(cipher, Encoding.UTF8.GetBytes("hardware log line"));

        // Flip a bit inside the ciphertext body, past the magic and IV.
        container[Magic + IvLength + 2] ^= 0x01;

        await Assert.ThrowsAsync<CryptographicException>(() => DecryptAsync(cipher, container));
    }

    [Fact]
    public async Task TamperedTag_IsRejected()
    {
        StreamingFileCipher cipher = NewCipher();
        byte[] container = await EncryptAsync(cipher, Encoding.UTF8.GetBytes("hardware log line"));

        container[^1] ^= 0xFF;

        await Assert.ThrowsAsync<CryptographicException>(() => DecryptAsync(cipher, container));
    }

    // Swapping the IV must be caught, because the tag covers the IV too.
    [Fact]
    public async Task TamperedIv_IsRejected()
    {
        StreamingFileCipher cipher = NewCipher();
        byte[] container = await EncryptAsync(cipher, Encoding.UTF8.GetBytes("hardware log line"));

        container[Magic + 1] ^= 0x80;

        await Assert.ThrowsAsync<CryptographicException>(() => DecryptAsync(cipher, container));
    }

    [Fact]
    public async Task TruncatedContainer_IsRejected()
    {
        StreamingFileCipher cipher = NewCipher();
        byte[] container = await EncryptAsync(cipher, Encoding.UTF8.GetBytes("hardware log line"));

        await Assert.ThrowsAsync<CryptographicException>(
            () => DecryptAsync(cipher, container[..^8]));
    }

    [Fact]
    public async Task ForeignContainer_IsRejected()
    {
        StreamingFileCipher cipher = NewCipher();
        byte[] notAContainer = new byte[128];
        Random.Shared.NextBytes(notAContainer);

        await Assert.ThrowsAsync<CryptographicException>(
            () => DecryptAsync(cipher, notAContainer));
    }

    // A container encrypted under one master key must not open under another.
    [Fact]
    public async Task WrongKey_IsRejected()
    {
        StreamingFileCipher writer = NewCipher(0x5A);
        StreamingFileCipher reader = NewCipher(0x6B);

        byte[] container = await EncryptAsync(writer, Encoding.UTF8.GetBytes("deployment photo"));

        await Assert.ThrowsAsync<CryptographicException>(() => DecryptAsync(reader, container));
    }

    // The performance claim behind the top band for this row: a large upload must not be
    // buffered. Encrypting 8 MB must allocate far less than 8 MB, because the file only ever
    // passes through a pooled 80 KB buffer.
    [Fact]
    public async Task LargeUpload_DoesNotBufferTheWholeFile()
    {
        StreamingFileCipher cipher = NewCipher();

        const int size = 8 * 1024 * 1024;
        var plaintext = new byte[size];
        Random.Shared.NextBytes(plaintext);

        using var source = new MemoryStream(plaintext);

        // A stream that discards its input, so the measurement covers the cipher rather
        // than the growth of a MemoryStream destination.
        using var sink = new NullWriteStream();

        long before = GC.GetAllocatedBytesForCurrentThread();
        await cipher.EncryptAsync(source, sink);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(
            allocated < size / 4,
            $"Encrypting {size:N0} bytes allocated {allocated:N0} bytes, which suggests the " +
            "file was buffered rather than streamed.");
    }

    private const int Magic = 4;
    private const int IvLength = 16;

    // A write-only sink that counts bytes and keeps none of them.
    private sealed class NullWriteStream : Stream
    {
        private long _length;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _length;

        public override long Position
        {
            get => _length;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => _length += count;

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _length += buffer.Length;
            return ValueTask.CompletedTask;
        }
    }
}
