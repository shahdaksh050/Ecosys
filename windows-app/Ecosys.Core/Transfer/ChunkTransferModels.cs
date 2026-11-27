namespace Ecosys.Core.Transfer;

public static class ChunkHeaderNames
{
    public const string Device = "X-Ecosys-Device";
    public const string FileId = "X-Ecosys-File-Id";
    public const string Offset = "X-Ecosys-Offset";
    public const string ChunkSha256 = "X-Ecosys-Chunk-Sha256";
    public const string Signature = "X-Ecosys-Signature";
}

public sealed record ChunkRange(long Offset, int Length);

public sealed record ChunkMetadata(
    string DeviceId,
    string TransferId,
    string FileId,
    long Offset,
    int Length,
    string ChunkSha256Hex,
    string SignatureHex);

public sealed record ChunkVerificationResult(bool IsValid, string? Error = null);
