namespace Ecosys.Core.Protocol;

public sealed record PairHelloPayload(
    string DeviceId,
    string DeviceName,
    string Platform,
    string PublicKeyB64,
    string PairingCode,
    int ProtocolVersion = 1);

public sealed record PairConfirmPayload(
    string DeviceId,
    string DeviceName,
    string Platform,
    string PublicKeyB64,
    bool Accepted,
    string? Reason = null);

public sealed record PingPayload(
    long Seq,
    long SentAtMs,
    string? Echo = null);

public sealed record StatusUpdatePayload(
    int? BatteryPercent = null,
    bool? IsCharging = null,
    string? ActiveFocusMode = null,
    bool? IsMirroringActive = null,
    string? AppVersion = null);

public sealed record TransferFileDescriptor(
    string Id,
    string Name,
    string MimeType,
    long SizeBytes,
    string Sha256);

public sealed record AirDropOfferPayload(
    string TransferId,
    bool AutoAccept,
    long TotalBytes,
    IReadOnlyList<TransferFileDescriptor> Files);

public sealed record AirDropAckPayload(
    string TransferId,
    bool Accepted,
    string? RejectedReason = null,
    IReadOnlyDictionary<string, long>? ResumeOffsets = null);

public sealed record AirDropCancelPayload(
    string TransferId,
    string? Reason = null);

public sealed record HandoffOpenPayload(
    string Kind,
    string Value,
    string? Title = null);

public sealed record ClipboardSyncPayload(
    string ChangeId,
    string ContentType,
    string? Text,
    string? DataB64,
    string OriginDeviceId,
    long CreatedAtMs);

public sealed record FocusSyncPayload(
    bool Enabled,
    string ModeName,
    string Source,
    long UpdatedAtMs);

public sealed record ScanRequestPayload(
    string RequestId,
    string? TargetFolder,
    bool CopyToClipboard,
    string OutputFormat);

public sealed record ScanResultPayload(
    string RequestId,
    bool Success,
    string? MimeType = null,
    string? TransferId = null,
    string? InlineDataB64 = null,
    string? Error = null);

public sealed record SketchRequestPayload(
    string RequestId,
    bool TransparentBackground,
    string OutputFormat);

public sealed record SketchResultPayload(
    string RequestId,
    bool Success,
    string? MimeType = null,
    string? TransferId = null,
    string? InlineDataB64 = null,
    string? Error = null);
