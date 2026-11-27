using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ecosys.Core.Crypto;

namespace Ecosys.Core.Protocol;

public static class ProtocolJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };
}

public sealed record EcosysEnvelope(
    [property: JsonRequired] int Version,
    [property: JsonRequired] string MsgId,
    [property: JsonRequired] string SenderDeviceId,
    [property: JsonRequired] long TimestampMs,
    [property: JsonRequired] string Type,
    [property: JsonRequired] string Nonce,
    [property: JsonRequired] string Ciphertext)
{
    public const int CurrentVersion = 1;

    public static byte[] BuildCanonicalAad(
        int version,
        string msgId,
        string senderDeviceId,
        long timestampMs,
        string type)
    {
        ValidateHeaderFields(version, msgId, senderDeviceId, timestampMs, type);
        return Encoding.UTF8.GetBytes($"{version}|{msgId}|{senderDeviceId}|{timestampMs}|{type}");
    }

    public static EcosysEnvelope Seal<T>(
        T payload,
        string msgId,
        string senderDeviceId,
        long timestampMs,
        string type,
        ReadOnlySpan<byte> sessionKey,
        ReadOnlySpan<byte> nonceOverride = default)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var aad = BuildCanonicalAad(CurrentVersion, msgId, senderDeviceId, timestampMs, type);

        byte[] nonce;
        if (nonceOverride.IsEmpty)
        {
            nonce = new byte[EcosysCrypto.NonceLength];
            RandomNumberGenerator.Fill(nonce);
        }
        else if (nonceOverride.Length == EcosysCrypto.NonceLength)
        {
            nonce = nonceOverride.ToArray();
        }
        else
        {
            throw new ArgumentException($"Nonce must be exactly {EcosysCrypto.NonceLength} bytes.", nameof(nonceOverride));
        }

        var plaintext = JsonSerializer.SerializeToUtf8Bytes(payload, ProtocolJson.Options);
        var ciphertextPlusTag = EcosysCrypto.EncryptAesGcm(sessionKey, nonce, plaintext, aad);

        return new EcosysEnvelope(
            CurrentVersion,
            msgId,
            senderDeviceId,
            timestampMs,
            type,
            Convert.ToBase64String(nonce),
            Convert.ToBase64String(ciphertextPlusTag));
    }

    public T Open<T>(ReadOnlySpan<byte> sessionKey)
    {
        var aad = BuildCanonicalAad(Version, MsgId, SenderDeviceId, TimestampMs, Type);

        byte[] nonceBytes;
        byte[] ciphertextPlusTag;
        try
        {
            nonceBytes = Convert.FromBase64String(Nonce);
            ciphertextPlusTag = Convert.FromBase64String(Ciphertext);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("Envelope nonce or ciphertext is not valid Base64.", ex);
        }

        if (nonceBytes.Length != EcosysCrypto.NonceLength)
        {
            throw new CryptographicException($"Envelope nonce must decode to {EcosysCrypto.NonceLength} bytes.");
        }

        var plaintext = EcosysCrypto.DecryptAesGcm(sessionKey, nonceBytes, ciphertextPlusTag, aad);
        var result = JsonSerializer.Deserialize<T>(plaintext, ProtocolJson.Options);
        if (result is null)
        {
            throw new JsonException($"Failed to deserialize envelope payload into {typeof(T).Name}.");
        }

        return result;
    }

    public string ToJson() => JsonSerializer.Serialize(this, ProtocolJson.Options);

    public static EcosysEnvelope FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("Envelope JSON cannot be empty.", nameof(json));
        }

        var envelope = JsonSerializer.Deserialize<EcosysEnvelope>(json, ProtocolJson.Options)
            ?? throw new JsonException("Deserialized EcosysEnvelope was null.");

        ValidateHeaderFields(
            envelope.Version,
            envelope.MsgId,
            envelope.SenderDeviceId,
            envelope.TimestampMs,
            envelope.Type);

        if (string.IsNullOrWhiteSpace(envelope.Nonce) || string.IsNullOrWhiteSpace(envelope.Ciphertext))
        {
            throw new JsonException("Envelope nonce and ciphertext must be non-empty.");
        }

        return envelope;
    }

    private static void ValidateHeaderFields(
        int version,
        string msgId,
        string senderDeviceId,
        long timestampMs,
        string type)
    {
        if (version != CurrentVersion)
        {
            throw new ArgumentOutOfRangeException(nameof(version), $"Unsupported envelope version {version}. Expected {CurrentVersion}.");
        }

        if (string.IsNullOrWhiteSpace(msgId) || !Guid.TryParseExact(msgId, "D", out var parsedGuid) || !string.Equals(msgId, parsedGuid.ToString("D"), StringComparison.Ordinal))
        {
            throw new ArgumentException("msgId must be a lowercase canonical UUID.", nameof(msgId));
        }

        if (string.IsNullOrEmpty(senderDeviceId) || senderDeviceId.Length > 128)
        {
            throw new ArgumentException("senderDeviceId must be 1..128 characters.", nameof(senderDeviceId));
        }

        if (senderDeviceId.IndexOfAny(['|', '\r', '\n']) >= 0)
        {
            throw new ArgumentException("senderDeviceId must not contain '|', '\\r', or '\\n'.", nameof(senderDeviceId));
        }

        if (timestampMs < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(timestampMs), "timestampMs must be >= 0.");
        }

        if (string.IsNullOrEmpty(type) || !EcosysMessageTypes.All.Contains(type))
        {
            throw new ArgumentException($"Unsupported Ecosys message type '{type}'.", nameof(type));
        }
    }
}
