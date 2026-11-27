using System.Collections.Frozen;

namespace Ecosys.Core.Protocol;

public static class EcosysMessageTypes
{
    public const string PairHello = "pair.hello";
    public const string PairConfirm = "pair.confirm";
    public const string Ping = "ping";
    public const string StatusUpdate = "status.update";
    public const string AirDropOffer = "airdrop.offer";
    public const string AirDropAck = "airdrop.ack";
    public const string AirDropCancel = "airdrop.cancel";
    public const string HandoffOpen = "handoff.open";
    public const string ClipboardSync = "clipboard.sync";
    public const string FocusSync = "focus.sync";
    public const string ScanRequest = "scan.request";
    public const string ScanResult = "scan.result";
    public const string SketchRequest = "sketch.request";
    public const string SketchResult = "sketch.result";

    public static readonly IReadOnlySet<string> All = new[]
    {
        PairHello,
        PairConfirm,
        Ping,
        StatusUpdate,
        AirDropOffer,
        AirDropAck,
        AirDropCancel,
        HandoffOpen,
        ClipboardSync,
        FocusSync,
        ScanRequest,
        ScanResult,
        SketchRequest,
        SketchResult
    }.ToFrozenSet(StringComparer.Ordinal);
}
