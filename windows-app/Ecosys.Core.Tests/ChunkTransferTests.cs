using System.Security.Cryptography;
using Ecosys.Core.Transfer;
using Xunit;

namespace Ecosys.Core.Tests;

public sealed class ChunkTransferTests
{
    [Fact]
    public void CalculateChunkRanges_HandlesZeroSingleExactAndRemainderSizes()
    {
        Assert.Empty(ChunkTransferHelper.CalculateChunkRanges(0, 1024));

        IReadOnlyList<ChunkRange> single = ChunkTransferHelper.CalculateChunkRanges(1, 1024);
        Assert.Single(single);
        Assert.Equal(new ChunkRange(0, 1), single[0]);

        IReadOnlyList<ChunkRange> exact = ChunkTransferHelper.CalculateChunkRanges(2048, 1024);
        Assert.Equal(2, exact.Count);
        Assert.Equal(new ChunkRange(0, 1024), exact[0]);
        Assert.Equal(new ChunkRange(1024, 1024), exact[1]);

        IReadOnlyList<ChunkRange> remainder = ChunkTransferHelper.CalculateChunkRanges(2500, 1024);
        Assert.Equal(3, remainder.Count);
        Assert.Equal(new ChunkRange(2048, 452), remainder[2]);
    }

    [Fact]
    public async Task ComputeSha256Hex_SyncAndAsyncStream_Match()
    {
        byte[] payload = "ecosys-chunk-transfer-payload"u8.ToArray();
        string syncHex = ChunkTransferHelper.ComputeSha256Hex(payload);

        await using var ms = new MemoryStream(payload);
        string asyncHex = await ChunkTransferHelper.ComputeSha256HexAsync(ms);

        Assert.Equal(64, syncHex.Length);
        Assert.Equal(syncHex, asyncHex);
        Assert.Equal(syncHex, syncHex.ToLowerInvariant());
    }

    [Fact]
    public void VerifyChunk_ValidatesHashAndBounds()
    {
        byte[] chunk = [1, 2, 3, 4, 5];
        string sha = ChunkTransferHelper.ComputeSha256Hex(chunk);

        Assert.True(ChunkTransferHelper.VerifyChunk(chunk, sha, 0, 10).IsValid);
        Assert.True(ChunkTransferHelper.VerifyChunk(chunk, sha.ToUpperInvariant(), 5, 10).IsValid);

        byte[] corrupted = [1, 2, 99, 4, 5];
        Assert.False(ChunkTransferHelper.VerifyChunk(corrupted, sha, 0, 10).IsValid);
        Assert.False(ChunkTransferHelper.VerifyChunk(chunk, sha, -1, 10).IsValid);
        Assert.False(ChunkTransferHelper.VerifyChunk(chunk, sha, 6, 10).IsValid);
    }

    [Fact]
    public void SignAndVerifyChunkSignature_DetectsTampering()
    {
        byte[] sessionKey = new byte[32];
        RandomNumberGenerator.Fill(sessionKey);
        string sha = ChunkTransferHelper.ComputeSha256Hex("hello"u8);

        string sig = ChunkTransferHelper.SignChunkHeader(sessionKey, "tx-1", "dev-1", "file-1", 0, sha);
        Assert.True(ChunkTransferHelper.VerifyChunkSignature(sessionKey, "tx-1", "dev-1", "file-1", 0, sha, sig));

        Assert.False(ChunkTransferHelper.VerifyChunkSignature(sessionKey, "tx-2", "dev-1", "file-1", 0, sha, sig));
        Assert.False(ChunkTransferHelper.VerifyChunkSignature(sessionKey, "tx-1", "dev-1", "file-1", 1, sha, sig));
        Assert.False(ChunkTransferHelper.VerifyChunkSignature(sessionKey, "tx-1", "dev-1", "file-1", 0, sha, new string('0', 64)));
    }
}
