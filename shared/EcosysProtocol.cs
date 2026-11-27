// EcosysProtocol.cs — Shared message protocol used by all Ecosys platform projects.
// No platform-specific dependencies; targets netstandard2.1 / net8.0.

using System;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ecosys.Shared
{
    // ─── Enum ───────────────────────────────────────────────────────────────────

    /// <summary>All message types that can flow over an Ecosys WebSocket channel.</summary>
    public enum MessageType
    {
        /// <summary>Periodic keep-alive sent every 15 s.</summary>
        Heartbeat,

        /// <summary>Initiates a pairing handshake (sender → receiver).</summary>
        Pair,

        /// <summary>Acknowledges an accepted pair request (receiver → sender).</summary>
        PairAck,

        /// <summary>Clipboard text / image pushed from one device to another.</summary>
        ClipboardSync,

        /// <summary>Requests the remote peer to accept an incoming file.</summary>
        FileTransferRequest,

        /// <summary>One binary chunk of an in-progress file transfer.</summary>
        FileTransferChunk,

        /// <summary>Signals that all chunks of a file have been sent.</summary>
        FileTransferComplete,

        /// <summary>Mirrors a notification from phone → desktop.</summary>
        NotificationMirror,

        /// <summary>Triggers a positive/negative action on a mirrored notification.</summary>
        NotificationAction,

        /// <summary>Hands off a URL from one device to another.</summary>
        HandoffUrl,

        /// <summary>Reports foreground-app / focus state change.</summary>
        FocusStateChange,

        /// <summary>Requests the remote device to perform a camera capture / scan / sketch.</summary>
        CaptureRequest,

        /// <summary>Response to a CaptureRequest; carries the resulting file or data.</summary>
        CaptureResponse,

        /// <summary>Requests the remote device to open the sketch canvas.</summary>
        SketchRequest,

        /// <summary>Response to a SketchRequest; carries the sketch image.</summary>
        SketchResponse,
    }

    // ─── Core envelope ──────────────────────────────────────────────────────────

    /// <summary>
    /// Top-level wire envelope. <see cref="Payload"/> is a JSON-serialised payload
    /// record whose shape is determined by <see cref="Type"/>.
    /// </summary>
    public sealed record EcosysMessage
    {
        [JsonPropertyName("type")]
        public MessageType Type { get; init; }

        /// <summary>Sender's unique device identifier (UUID).</summary>
        [JsonPropertyName("deviceId")]
        public string? DeviceId { get; init; }

        /// <summary>JSON-serialised payload; <c>null</c> for Heartbeat messages.</summary>
        [JsonPropertyName("payload")]
        public string? Payload { get; init; }

        [JsonPropertyName("ts")]
        public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

        // ── Factory helpers ──────────────────────────────────────────────────

        /// <summary>Creates a Heartbeat message.</summary>
        public static EcosysMessage Heartbeat(string deviceId) => new()
        {
            Type = MessageType.Heartbeat,
            DeviceId = deviceId,
        };

        /// <summary>Serialises a typed payload into a new <see cref="EcosysMessage"/>.</summary>
        public static EcosysMessage Create<T>(MessageType type, string deviceId, T payload)
            where T : class
            => new()
            {
                Type = type,
                DeviceId = deviceId,
                Payload = JsonSerializer.Serialize(payload, EcosysJson.Options),
            };

        /// <summary>Deserialises the <see cref="Payload"/> into the requested type.</summary>
        public T? GetPayload<T>() where T : class
        {
            if (Payload is null) return null;
            return JsonSerializer.Deserialize<T>(Payload, EcosysJson.Options);
        }
    }

    // ─── Payload records ────────────────────────────────────────────────────────

    /// <summary>Payload for <see cref="MessageType.Pair"/> and <see cref="MessageType.PairAck"/>.</summary>
    public sealed record PairPayload
    {
        [JsonPropertyName("publicKeyBase64")]
        public string PublicKeyBase64 { get; init; } = string.Empty;

        [JsonPropertyName("deviceName")]
        public string DeviceName { get; init; } = string.Empty;

        /// <summary>e.g. "Windows", "Android", "iOS".</summary>
        [JsonPropertyName("platform")]
        public string Platform { get; init; } = string.Empty;
    }

    /// <summary>Payload for <see cref="MessageType.ClipboardSync"/>.</summary>
    public sealed record ClipboardPayload
    {
        [JsonPropertyName("text")]
        public string Text { get; init; } = string.Empty;

        /// <summary>Base-64-encoded PNG; <c>null</c> when only text is present.</summary>
        [JsonPropertyName("imageBase64")]
        public string? ImageBase64 { get; init; }
    }

    /// <summary>Payload for <see cref="MessageType.FileTransferRequest"/>.</summary>
    public sealed record FileTransferRequestPayload
    {
        /// <summary>Unique transfer session ID (UUID).</summary>
        [JsonPropertyName("fileId")]
        public string FileId { get; init; } = string.Empty;

        [JsonPropertyName("fileName")]
        public string FileName { get; init; } = string.Empty;

        [JsonPropertyName("fileSizeBytes")]
        public long FileSizeBytes { get; init; }

        [JsonPropertyName("mimeType")]
        public string MimeType { get; init; } = string.Empty;

        /// <summary>When <c>true</c> the receiver should auto-accept without prompting.</summary>
        [JsonPropertyName("autoAccept")]
        public bool AutoAccept { get; init; }
    }

    /// <summary>Payload for <see cref="MessageType.FileTransferChunk"/>.</summary>
    public sealed record FileChunkPayload
    {
        [JsonPropertyName("fileId")]
        public string FileId { get; init; } = string.Empty;

        [JsonPropertyName("chunkIndex")]
        public int ChunkIndex { get; init; }

        [JsonPropertyName("totalChunks")]
        public int TotalChunks { get; init; }

        /// <summary>Base-64-encoded raw chunk bytes.</summary>
        [JsonPropertyName("dataBase64")]
        public string DataBase64 { get; init; } = string.Empty;
    }

    /// <summary>Payload for <see cref="MessageType.NotificationMirror"/>.</summary>
    public sealed record NotificationPayload
    {
        /// <summary>Platform-specific notification UID for deduplication.</summary>
        [JsonPropertyName("notificationUid")]
        public string NotificationUid { get; init; } = string.Empty;

        [JsonPropertyName("appId")]
        public string AppId { get; init; } = string.Empty;

        [JsonPropertyName("appName")]
        public string AppName { get; init; } = string.Empty;

        [JsonPropertyName("title")]
        public string Title { get; init; } = string.Empty;

        [JsonPropertyName("message")]
        public string Message { get; init; } = string.Empty;

        [JsonPropertyName("eventDate")]
        public DateTimeOffset EventDate { get; init; }

        [JsonPropertyName("hasPositiveAction")]
        public bool HasPositiveAction { get; init; }

        [JsonPropertyName("hasNegativeAction")]
        public bool HasNegativeAction { get; init; }

        /// <summary>Auto-extracted OTP code if present in <see cref="Message"/>.</summary>
        [JsonPropertyName("otpCode")]
        public string? OtpCode { get; init; }
    }

    /// <summary>Payload for <see cref="MessageType.NotificationAction"/>.</summary>
    public sealed record NotificationActionPayload
    {
        [JsonPropertyName("notificationUid")]
        public string NotificationUid { get; init; } = string.Empty;

        /// <summary>"positive", "negative", or "dismiss".</summary>
        [JsonPropertyName("action")]
        public string Action { get; init; } = string.Empty;
    }

    /// <summary>Payload for <see cref="MessageType.HandoffUrl"/>.</summary>
    public sealed record HandoffPayload
    {
        [JsonPropertyName("url")]
        public string Url { get; init; } = string.Empty;

        [JsonPropertyName("title")]
        public string? Title { get; init; }

        [JsonPropertyName("sourceApp")]
        public string? SourceApp { get; init; }
    }

    /// <summary>Payload for <see cref="MessageType.FocusStateChange"/>.</summary>
    public sealed record FocusPayload
    {
        /// <summary><c>true</c> when the device's focus session is active.</summary>
        [JsonPropertyName("isActive")]
        public bool IsActive { get; init; }

        /// <summary>Human-readable name for the current focus mode.</summary>
        [JsonPropertyName("focusName")]
        public string FocusName { get; init; } = string.Empty;
    }

    /// <summary>
    /// Payload for <see cref="MessageType.CaptureRequest"/> and
    /// <see cref="MessageType.CaptureResponse"/>.
    /// </summary>
    public sealed record CapturePayload
    {
        /// <summary>"scan" | "photo" | "sketch".</summary>
        [JsonPropertyName("captureType")]
        public string CaptureType { get; init; } = "photo";

        /// <summary>
        /// For a Response: file ID under which the captured data can be fetched.
        /// <c>null</c> for a Request or when capture was cancelled.
        /// </summary>
        [JsonPropertyName("fileId")]
        public string? FileId { get; init; }
    }

    // ─── Serialization helpers ──────────────────────────────────────────────────

    /// <summary>Shared <see cref="JsonSerializerOptions"/> used throughout Ecosys.</summary>
    public static class EcosysJson
    {
        public static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
            WriteIndented = false,
        };

        /// <summary>Serialises an <see cref="EcosysMessage"/> to a UTF-8 byte array.</summary>
        public static byte[] SerializeMessage(EcosysMessage message)
            => JsonSerializer.SerializeToUtf8Bytes(message, Options);

        /// <summary>Deserialises an <see cref="EcosysMessage"/> from a UTF-8 byte array.</summary>
        public static EcosysMessage? DeserializeMessage(byte[] bytes)
            => JsonSerializer.Deserialize<EcosysMessage>(bytes, Options);

        /// <summary>Deserialises an <see cref="EcosysMessage"/> from a UTF-8 span.</summary>
        public static EcosysMessage? DeserializeMessage(ReadOnlySpan<byte> bytes)
            => JsonSerializer.Deserialize<EcosysMessage>(bytes, Options);

        /// <summary>Serialises any object to a compact JSON string.</summary>
        public static string ToJson<T>(T value) where T : class
            => JsonSerializer.Serialize(value, Options);

        /// <summary>Deserialises a JSON string into <typeparamref name="T"/>.</summary>
        public static T? FromJson<T>(string json) where T : class
            => JsonSerializer.Deserialize<T>(json, Options);

        /// <summary>
        /// Produces the QR pairing payload: a URL-safe base-64-encoded JSON string
        /// <c>{"pk":"...","name":"...","v":1}</c>.
        /// </summary>
        public static string BuildQrPairingString(string publicKeyBase64, string deviceName)
        {
            var obj = new { pk = publicKeyBase64, name = deviceName, v = 1 };
            string json = JsonSerializer.Serialize(obj, Options);
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }

        /// <summary>Parses a QR pairing string produced by <see cref="BuildQrPairingString"/>.</summary>
        public static (string PublicKeyBase64, string DeviceName, int Version) ParseQrPairingString(string qr)
        {
            // restore base64url → standard base64
            string b64 = qr.Replace('-', '+').Replace('_', '/');
            int pad = (4 - b64.Length % 4) % 4;
            b64 += new string('=', pad);

            byte[] jsonBytes = Convert.FromBase64String(b64);
            using var doc = JsonDocument.Parse(jsonBytes);
            var root = doc.RootElement;

            string pk = root.GetProperty("pk").GetString() ?? string.Empty;
            string name = root.GetProperty("name").GetString() ?? string.Empty;
            int v = root.GetProperty("v").GetInt32();
            return (pk, name, v);
        }
    }
}
