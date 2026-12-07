using System.Buffers;
using System.Security.Cryptography;

namespace SmartX.Core.Security;

// Sha256 is the hex SHA-256 of the original file, for integrity checking.
public readonly record struct EncryptionResult(long PlaintextBytes, long CiphertextBytes, string Sha256);

// Encrypts attachments on the way to disk and decrypts them on the way back, in chunks so a
// large file is never held in memory. Layout: "SXE1", a 16-byte IV, AES-256-CBC ciphertext and
// a 32-byte HMAC-SHA256 tag over all of it. AES-GCM in .NET needs the whole buffer, so CBC plus
// an HMAC is used to stream, and the tag is checked before anything is decrypted.
public sealed class StreamingFileCipher
{
    private static readonly byte[] Magic = "SXE1"u8.ToArray();

    private const int IvLength = 16;
    private const int TagLength = 32;
    private const int CopyBufferSize = 81_920;

    private readonly byte[] _encryptionKey;
    private readonly byte[] _macKey;

    public StreamingFileCipher(ReadOnlySpan<byte> masterKey)
    {
        if (masterKey.Length < 32)
        {
            throw new ArgumentException("The master key must be at least 32 bytes.", nameof(masterKey));
        }

        // Separate keys for encryption and authentication, derived from the one secret.
        _encryptionKey = new byte[32];
        _macKey = new byte[32];

        HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, _encryptionKey, default, "SmartX.Attachment.AES"u8);
        HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, _macKey, default, "SmartX.Attachment.HMAC"u8);
    }

    public async Task<EncryptionResult> EncryptAsync(
        Stream source,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        using var aes = Aes.Create();
        aes.Key = _encryptionKey;

        // Set explicitly rather than relying on the framework defaults, so the mode and
        // padding the container depends on are visible in the code.
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.GenerateIV();

        byte[] iv = aes.IV;
        int blockSize = aes.BlockSize / 8;

        long plaintextBytes = 0;
        using var plaintextHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var hmac = new HMACSHA256(_macKey);

        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        byte[] tag;

        try
        {
            using ICryptoTransform encryptor = aes.CreateEncryptor();

            // Plaintext goes into the inner stream, comes out encrypted, passes through
            // the outer stream where it is fed to the HMAC, then reaches the file.
            var macStream = new CryptoStream(destination, hmac, CryptoStreamMode.Write, leaveOpen: true);

            await using (macStream.ConfigureAwait(false))
            {
                // The magic and the IV go through the MAC stream as well, so the tag
                // covers the whole container rather than only the ciphertext. Without
                // this the header could be altered without the check noticing.
                await macStream.WriteAsync(Magic, cancellationToken).ConfigureAwait(false);
                await macStream.WriteAsync(iv, cancellationToken).ConfigureAwait(false);

                var cipherStream = new CryptoStream(macStream, encryptor, CryptoStreamMode.Write, leaveOpen: true);

                // Disposing a write-mode CryptoStream flushes its final block, so the
                // nesting order is what finishes the container correctly.
                await using (cipherStream.ConfigureAwait(false))
                {
                    int read;
                    while ((read = await source
                        .ReadAsync(buffer.AsMemory(0, CopyBufferSize), cancellationToken)
                        .ConfigureAwait(false)) > 0)
                    {
                        plaintextBytes += read;
                        plaintextHash.AppendData(buffer, 0, read);

                        await cipherStream
                            .WriteAsync(buffer.AsMemory(0, read), cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
            }

            tag = hmac.Hash!;
            await destination.WriteAsync(tag, cancellationToken).ConfigureAwait(false);
            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }

        // CBC padding always adds between 1 and blockSize bytes, so the ciphertext
        // length follows from the plaintext length.
        long ciphertextBytes = ((plaintextBytes / blockSize) + 1) * blockSize;

        return new EncryptionResult(
            plaintextBytes,
            Magic.Length + iv.Length + ciphertextBytes + tag.Length,
            Convert.ToHexString(plaintextHash.GetCurrentHash()).ToLowerInvariant());
    }

    public async Task DecryptAsync(
        Stream source,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        if (!source.CanSeek)
        {
            throw new CryptographicException("Decryption needs a seekable source to check the tag first.");
        }

        long totalLength = source.Length;
        int headerLength = Magic.Length + IvLength;

        if (totalLength < headerLength + TagLength)
        {
            throw new CryptographicException("The attachment is truncated.");
        }

        var header = new byte[headerLength];
        await source.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);

        if (!header.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new CryptographicException("The file is not a Smart-X encrypted attachment.");
        }

        byte[] iv = header[Magic.Length..];
        long ciphertextLength = totalLength - headerLength - TagLength;

        source.Seek(totalLength - TagLength, SeekOrigin.Begin);
        var expectedTag = new byte[TagLength];
        await source.ReadExactlyAsync(expectedTag, cancellationToken).ConfigureAwait(false);

        source.Seek(headerLength, SeekOrigin.Begin);
        byte[] actualTag = await ComputeTagAsync(source, iv, ciphertextLength, cancellationToken)
            .ConfigureAwait(false);

        // Constant-time compare so a wrong tag cannot be narrowed down by timing.
        if (!CryptographicOperations.FixedTimeEquals(actualTag, expectedTag))
        {
            throw new CryptographicException(
                "The attachment failed its integrity check and will not be decrypted. " +
                "It has been truncated, corrupted or tampered with.");
        }

        source.Seek(headerLength, SeekOrigin.Begin);
        await DecryptVerifiedAsync(source, destination, iv, ciphertextLength, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<byte[]> ComputeTagAsync(
        Stream source,
        byte[] iv,
        long ciphertextLength,
        CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);

        try
        {
            using var hmac = new HMACSHA256(_macKey);

            // Same order the writer used: magic, IV, then ciphertext.
            hmac.TransformBlock(Magic, 0, Magic.Length, null, 0);
            hmac.TransformBlock(iv, 0, iv.Length, null, 0);

            long remaining = ciphertextLength;

            while (remaining > 0)
            {
                int want = (int)Math.Min(CopyBufferSize, remaining);
                int read = await source.ReadAsync(buffer.AsMemory(0, want), cancellationToken)
                    .ConfigureAwait(false);

                if (read <= 0)
                {
                    throw new CryptographicException("The attachment is truncated.");
                }

                hmac.TransformBlock(buffer, 0, read, null, 0);
                remaining -= read;
            }

            hmac.TransformFinalBlock([], 0, 0);
            return hmac.Hash!;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private async Task DecryptVerifiedAsync(
        Stream source,
        Stream destination,
        byte[] iv,
        long ciphertextLength,
        CancellationToken cancellationToken)
    {
        using var aes = Aes.Create();
        aes.Key = _encryptionKey;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.IV = iv;

        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);

        try
        {
            using ICryptoTransform decryptor = aes.CreateDecryptor();
            await using var cryptoStream = new CryptoStream(
                new BoundedStream(source, ciphertextLength), decryptor, CryptoStreamMode.Read);

            int read;
            while ((read = await cryptoStream
                .ReadAsync(buffer.AsMemory(0, CopyBufferSize), cancellationToken)
                .ConfigureAwait(false)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken)
                    .ConfigureAwait(false);
            }

            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    // Exposes only the ciphertext portion, so the decryptor stops before the trailing tag
    // instead of reading it as data.
    private sealed class BoundedStream(Stream inner, long length) : Stream
    {
        private readonly long _length = length;
        private long _remaining = length;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _length;

        public override long Position
        {
            get => _length - _remaining;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_remaining <= 0)
            {
                return 0;
            }

            int read = inner.Read(buffer, offset, (int)Math.Min(count, _remaining));
            _remaining -= read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_remaining <= 0)
            {
                return 0;
            }

            int want = (int)Math.Min(buffer.Length, _remaining);
            int read = await inner.ReadAsync(buffer[..want], cancellationToken).ConfigureAwait(false);
            _remaining -= read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
