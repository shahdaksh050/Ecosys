using System.Security.Cryptography;
using System.Text;
using Ecosys.Core.Crypto;

namespace Ecosys.Core.Transfer;

public static class ChunkTransferHelper
{
    public const int DefaultChunkSize = 1_048_576; // 1 MiB

    public static string ComputeSha256Hex(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(data, hash);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task<string> ComputeSha256HexAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static IReadOnlyList<ChunkRange> CalculateChunkRanges(long totalSize, int chunkSize = DefaultChunkSize)
    {
        if (totalSize < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalSize), "Total file size cannot be negative.");
        }

        if (chunkSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkSize), "Chunk size must be positive.");
        }

        if (totalSize == 0)
        {
            return Array.Empty<ChunkRange>();
        }

        var ranges = new List<ChunkRange>();
        long offset = 0;
        while (offset < totalSize)
        {
            int length = (int)Math.Min(chunkSize, totalSize - offset);
            ranges.Add(new ChunkRange(offset, length));
            offset += length;
        }

        return ranges;
    }

    public static ChunkVerificationResult VerifyChunk(
        ReadOnlySpan<byte> chunk,
        string expectedSha256Hex,
        long offset,
        long totalFileSize)
    {
        if (offset < 0)
        {
            return new ChunkVerificationResult(false, "Chunk offset cannot be negative.");
        }

        if (totalFileSize < 0)
        {
            return new ChunkVerificationResult(false, "Total file size cannot be negative.");
        }

        if (offset + chunk.Length > totalFileSize)
        {
            return new ChunkVerificationResult(false, "Chunk range exceeds total file size.");
        }

        if (string.IsNullOrWhiteSpace(expectedSha256Hex) || expectedSha256Hex.Length != 64)
        {
            return new ChunkVerificationResult(false, "Expected SHA-256 hex digest must be 64 hex characters.");
        }

        string actualHex = ComputeSha256Hex(chunk);
        byte[] actualBytes = Encoding.ASCII.GetBytes(actualHex);
        byte[] expectedBytes = Encoding.ASCII.GetBytes(expectedSha256Hex.Trim().ToLowerInvariant());

        if (!CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes))
        {
            return new ChunkVerificationResult(false, "Chunk SHA-256 digest mismatch.");
        }

        return new ChunkVerificationResult(true);
    }

    public static string SignChunkHeader(
        ReadOnlySpan<byte> sessionKey32,
        string transferId,
        string deviceId,
        string fileId,
        long offset,
        string chunkSha256Hex)
    {
        if (sessionKey32.Length != EcosysCrypto.KeyLength)
        {
            throw new ArgumentException($"Session key must be {EcosysCrypto.KeyLength} bytes.", nameof(sessionKey32));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(transferId);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(chunkSha256Hex);
        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), "Offset cannot be negative.");
        }

        byte[] canonical = Encoding.UTF8.GetBytes(
            $"{transferId}|{deviceId}|{fileId}|{offset}|{chunkSha256Hex.Trim().ToLowerInvariant()}");
        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(sessionKey32, canonical, mac);
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    public static bool VerifyChunkSignature(
        ReadOnlySpan<byte> sessionKey32,
        string transferId,
        string deviceId,
        string fileId,
        long offset,
        string chunkSha256Hex,
        string signatureHex)
    {
        if (string.IsNullOrWhiteSpace(signatureHex) || signatureHex.Length != 64)
        {
            return false;
        }

        string expected = SignChunkHeader(sessionKey32, transferId, deviceId, fileId, offset, chunkSha256Hex);
        byte[] expectedBytes = Encoding.ASCII.GetBytes(expected);
        byte[] providedBytes = Encoding.ASCII.GetBytes(signatureHex.Trim().ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }
}
