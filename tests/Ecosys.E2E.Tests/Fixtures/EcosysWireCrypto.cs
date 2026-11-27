using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Ecosys.E2E.Tests.Fixtures;

public sealed record EcosysEnvelopeV1(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("msgId")] string MsgId,
    [property: JsonPropertyName("senderDeviceId")] string SenderDeviceId,
    [property: JsonPropertyName("timestampMs")] long TimestampMs,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("nonce")] string Nonce,
    [property: JsonPropertyName("ciphertext")] string Ciphertext)
{
    public string ToJson() => JsonSerializer.Serialize(this, EcosysWireCrypto.JsonOptions);
}

public sealed record PairingQrPayload(
    int V,
    string Id,
    string Name,
    int Port,
    string Pk,
    string Code);

public static partial class EcosysWireCrypto
{
    public const int ProtocolVersion = 1;
    public const string HkdfSalt = "ecosys-v1";
    public const int KeySizeBytes = 32;
    public const int NonceSizeBytes = 12;
    public const int TagSizeBytes = 16;

    // Curve25519 prime p = 2^255 - 19 and Montgomery constant a24 = (486662 - 2) / 4 = 121665
    private static readonly BigInteger Curve25519Prime = (BigInteger.One << 255) - 19;
    private static readonly BigInteger Curve25519A24 = new(121665);
    private static readonly byte[] Curve25519BasePoint = CreateBasePoint();

    public static readonly IReadOnlySet<string> AllowedMessageTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "pair.hello",
        "pair.confirm",
        "ping",
        "status.update",
        "airdrop.offer",
        "airdrop.ack",
        "airdrop.cancel",
        "handoff.open",
        "clipboard.sync",
        "focus.sync",
        "scan.request",
        "scan.result",
        "sketch.request",
        "sketch.result"
    };

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private static byte[] CreateBasePoint()
    {
        var u = new byte[KeySizeBytes];
        u[0] = 9;
        return u;
    }

    public static byte[] X25519(byte[] scalar, byte[] uCoord)
    {
        ArgumentNullException.ThrowIfNull(scalar);
        ArgumentNullException.ThrowIfNull(uCoord);
        return X25519(scalar.AsSpan(), uCoord.AsSpan());
    }

    public static byte[] X25519(ReadOnlySpan<byte> scalar, ReadOnlySpan<byte> uCoord)
    {
        if (scalar.Length != KeySizeBytes)
        {
            throw new ArgumentException($"X25519 scalar must be {KeySizeBytes} bytes.", nameof(scalar));
        }

        if (uCoord.Length != KeySizeBytes)
        {
            throw new ArgumentException($"X25519 u-coordinate must be {KeySizeBytes} bytes.", nameof(uCoord));
        }

        Span<byte> clampedScalar = stackalloc byte[KeySizeBytes];
        scalar.CopyTo(clampedScalar);
        clampedScalar[0] &= 248;
        clampedScalar[31] &= 127;
        clampedScalar[31] |= 64;

        Span<byte> maskedU = stackalloc byte[KeySizeBytes];
        uCoord.CopyTo(maskedU);
        maskedU[31] &= 127; // RFC 7748 Section 5: decodeUCoordinate masks MSB

        BigInteger k = new(clampedScalar, isUnsigned: true, isBigEndian: false);
        BigInteger u = ModP(new BigInteger(maskedU, isUnsigned: true, isBigEndian: false));

        BigInteger x1 = u;
        BigInteger x2 = BigInteger.One;
        BigInteger z2 = BigInteger.Zero;
        BigInteger x3 = u;
        BigInteger z3 = BigInteger.One;
        int swap = 0;

        for (int t = 254; t >= 0; t--)
        {
            int kt = ((k >> t) & BigInteger.One) == BigInteger.One ? 1 : 0;
            swap ^= kt;
            if (swap != 0)
            {
                (x2, x3) = (x3, x2);
                (z2, z3) = (z3, z2);
            }

            swap = kt;

            BigInteger a = ModP(x2 + z2);
            BigInteger aa = ModP(a * a);
            BigInteger b = ModP(x2 - z2);
            BigInteger bb = ModP(b * b);
            BigInteger e = ModP(aa - bb);
            BigInteger c = ModP(x3 + z3);
            BigInteger d = ModP(x3 - z3);
            BigInteger da = ModP(d * a);
            BigInteger cb = ModP(c * b);

            BigInteger daPlusCb = ModP(da + cb);
            BigInteger daMinusCb = ModP(da - cb);

            x3 = ModP(daPlusCb * daPlusCb);
            z3 = ModP(x1 * ModP(daMinusCb * daMinusCb));
            x2 = ModP(aa * bb);
            z2 = ModP(e * ModP(aa + ModP(Curve25519A24 * e)));
        }

        if (swap != 0)
        {
            (x2, x3) = (x3, x2);
            (z2, z3) = (z3, z2);
        }

        BigInteger zInv = BigInteger.ModPow(z2, Curve25519Prime - 2, Curve25519Prime);
        BigInteger result = ModP(x2 * zInv);

        byte[] output = new byte[KeySizeBytes];
        byte[] littleEndian = result.ToByteArray(isUnsigned: true, isBigEndian: false);
        Array.Copy(littleEndian, 0, output, 0, Math.Min(littleEndian.Length, KeySizeBytes));
        return output;
    }

    public static byte[] X25519PublicFromPrivate(ReadOnlySpan<byte> privateKey)
    {
        return X25519(privateKey, Curve25519BasePoint);
    }

    public static (byte[] PrivateKey, byte[] PublicKey) GenerateX25519KeyPair()
    {
        byte[] priv = RandomNumberGenerator.GetBytes(KeySizeBytes);
        priv[0] &= 248;
        priv[31] &= 127;
        priv[31] |= 64;
        byte[] pub = X25519PublicFromPrivate(priv);
        return (priv, pub);
    }

    public static bool IsAllZero(ReadOnlySpan<byte> data)
    {
        byte acc = 0;
        for (int i = 0; i < data.Length; i++)
        {
            acc |= data[i];
        }

        return acc == 0;
    }

    public static void ValidateNonZeroSharedSecret(ReadOnlySpan<byte> sharedSecret)
    {
        if (sharedSecret.Length != KeySizeBytes || IsAllZero(sharedSecret))
        {
            throw new CryptographicException("X25519 shared secret is all-zero (low-order or invalid peer public key).");
        }
    }

    public static string BuildSortedPairInfo(string deviceIdA, string deviceIdB)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceIdA);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceIdB);

        string a = deviceIdA.Trim().ToLowerInvariant();
        string b = deviceIdB.Trim().ToLowerInvariant();
        return string.CompareOrdinal(a, b) <= 0 ? $"{a}|{b}" : $"{b}|{a}";
    }

    public static byte[] DeriveSessionKey(ReadOnlySpan<byte> sharedSecret, string deviceIdA, string deviceIdB)
    {
        ValidateNonZeroSharedSecret(sharedSecret);
        byte[] salt = Encoding.UTF8.GetBytes(HkdfSalt);
        byte[] info = Encoding.UTF8.GetBytes(BuildSortedPairInfo(deviceIdA, deviceIdB));
        byte[] sessionKey = new byte[KeySizeBytes];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, sharedSecret, sessionKey, salt, info);
        return sessionKey;
    }

    public static string BuildCanonicalAad(int version, string msgId, string senderDeviceId, long timestampMs, string type)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{version}|{msgId}|{senderDeviceId}|{timestampMs}|{type}");
    }

    public static byte[] BuildCanonicalAadBytes(int version, string msgId, string senderDeviceId, long timestampMs, string type)
    {
        return Encoding.UTF8.GetBytes(BuildCanonicalAad(version, msgId, senderDeviceId, timestampMs, type));
    }

    public static EcosysEnvelopeV1 SealEnvelope(
        ReadOnlySpan<byte> sessionKey,
        string senderDeviceId,
        string type,
        string plaintextJson,
        string? msgId = null,
        long? timestampMs = null,
        ReadOnlySpan<byte> nonce = default)
    {
        if (sessionKey.Length != KeySizeBytes)
        {
            throw new ArgumentException($"Session key must be {KeySizeBytes} bytes.", nameof(sessionKey));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(senderDeviceId);
        if (senderDeviceId.IndexOfAny(['|', '\r', '\n']) >= 0)
        {
            throw new ArgumentException("senderDeviceId cannot contain '|', '\\r', or '\\n'.", nameof(senderDeviceId));
        }

        if (!AllowedMessageTypes.Contains(type))
        {
            throw new ArgumentException($"Unsupported envelope type '{type}'.", nameof(type));
        }

        ArgumentNullException.ThrowIfNull(plaintextJson);

        string resolvedMsgId = string.IsNullOrWhiteSpace(msgId)
            ? Guid.NewGuid().ToString("D").ToLowerInvariant()
            : msgId.Trim().ToLowerInvariant();
        long resolvedTimestampMs = timestampMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        Span<byte> nonceBuf = stackalloc byte[NonceSizeBytes];
        if (nonce.IsEmpty)
        {
            RandomNumberGenerator.Fill(nonceBuf);
        }
        else if (nonce.Length == NonceSizeBytes)
        {
            nonce.CopyTo(nonceBuf);
        }
        else
        {
            throw new ArgumentException($"Nonce must be {NonceSizeBytes} bytes.", nameof(nonce));
        }

        byte[] plaintextBytes = Encoding.UTF8.GetBytes(plaintextJson);
        byte[] combined = new byte[plaintextBytes.Length + TagSizeBytes];
        Span<byte> cipherSpan = combined.AsSpan(0, plaintextBytes.Length);
        Span<byte> tagSpan = combined.AsSpan(plaintextBytes.Length, TagSizeBytes);
        byte[] aadBytes = BuildCanonicalAadBytes(ProtocolVersion, resolvedMsgId, senderDeviceId, resolvedTimestampMs, type);

        using var aesGcm = new AesGcm(sessionKey, TagSizeBytes);
        aesGcm.Encrypt(nonceBuf, plaintextBytes, cipherSpan, tagSpan, aadBytes);

        return new EcosysEnvelopeV1(
            ProtocolVersion,
            resolvedMsgId,
            senderDeviceId,
            resolvedTimestampMs,
            type,
            Convert.ToBase64String(nonceBuf),
            Convert.ToBase64String(combined));
    }

    public static string OpenEnvelope(ReadOnlySpan<byte> sessionKey, EcosysEnvelopeV1 envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        if (sessionKey.Length != KeySizeBytes)
        {
            throw new ArgumentException($"Session key must be {KeySizeBytes} bytes.", nameof(sessionKey));
        }

        if (envelope.Version != ProtocolVersion)
        {
            throw new CryptographicException($"Unsupported envelope version '{envelope.Version}'.");
        }

        if (string.IsNullOrWhiteSpace(envelope.SenderDeviceId) ||
            envelope.SenderDeviceId.IndexOfAny(['|', '\r', '\n']) >= 0)
        {
            throw new CryptographicException("Invalid senderDeviceId in envelope header.");
        }

        if (!AllowedMessageTypes.Contains(envelope.Type))
        {
            throw new CryptographicException($"Unsupported envelope type '{envelope.Type}'.");
        }

        byte[] nonceBytes = Convert.FromBase64String(envelope.Nonce);
        if (nonceBytes.Length != NonceSizeBytes)
        {
            throw new CryptographicException($"Invalid nonce length {nonceBytes.Length}; expected {NonceSizeBytes}.");
        }

        byte[] combined = Convert.FromBase64String(envelope.Ciphertext);
        if (combined.Length < TagSizeBytes)
        {
            throw new CryptographicException($"Invalid ciphertext length {combined.Length}; minimum is {TagSizeBytes} bytes.");
        }

        int cipherLength = combined.Length - TagSizeBytes;
        ReadOnlySpan<byte> cipherSpan = combined.AsSpan(0, cipherLength);
        ReadOnlySpan<byte> tagSpan = combined.AsSpan(cipherLength, TagSizeBytes);
        byte[] plaintextBytes = new byte[cipherLength];
        byte[] aadBytes = BuildCanonicalAadBytes(
            envelope.Version,
            envelope.MsgId,
            envelope.SenderDeviceId,
            envelope.TimestampMs,
            envelope.Type);

        using var aesGcm = new AesGcm(sessionKey, TagSizeBytes);
        aesGcm.Decrypt(nonceBytes, cipherSpan, tagSpan, plaintextBytes, aadBytes);
        return Encoding.UTF8.GetString(plaintextBytes);
    }

    public static (EcosysEnvelopeV1 Envelope, string PlaintextJson) OpenEnvelopeJson(
        ReadOnlySpan<byte> sessionKey,
        string envelopeJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(envelopeJson);
        EcosysEnvelopeV1 envelope = JsonSerializer.Deserialize<EcosysEnvelopeV1>(envelopeJson, JsonOptions)
            ?? throw new JsonException("Failed to deserialize EcosysEnvelopeV1.");

        string plaintext = OpenEnvelope(sessionKey, envelope);
        return (envelope, plaintext);
    }

    public static string BuildPairingQrUri(PairingQrPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ValidatePairingPayload(payload);

        string id = payload.Id.Trim().ToLowerInvariant();
        string name = Uri.EscapeDataString(payload.Name);
        string pk = Uri.EscapeDataString(payload.Pk);
        string code = Uri.EscapeDataString(payload.Code);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"ecosys://pair?v={payload.V}&id={id}&name={name}&port={payload.Port}&pk={pk}&code={code}");
    }

    public static PairingQrPayload ParsePairingQrUri(string uri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);

        if (!Uri.TryCreate(uri.Trim(), UriKind.Absolute, out Uri? parsed))
        {
            throw new FormatException("Invalid pairing QR URI format.");
        }

        if (!string.Equals(parsed.Scheme, "ecosys", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(parsed.Host, "pair", StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException($"Unexpected pairing URI scheme/host '{parsed.Scheme}://{parsed.Host}'.");
        }

        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        string rawQuery = parsed.Query.TrimStart('?');
        foreach (string segment in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = segment.IndexOf('=');
            if (eq <= 0)
            {
                throw new FormatException($"Malformed query parameter '{segment}' in pairing URI.");
            }

            string key = Uri.UnescapeDataString(segment[..eq]);
            string value = Uri.UnescapeDataString(segment[(eq + 1)..]);
            query[key] = value;
        }

        if (!query.TryGetValue("v", out string? vStr) || !int.TryParse(vStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
        {
            throw new FormatException("Missing or invalid 'v' parameter in pairing URI.");
        }

        if (!query.TryGetValue("id", out string? id))
        {
            throw new FormatException("Missing 'id' parameter in pairing URI.");
        }

        if (!query.TryGetValue("name", out string? name))
        {
            throw new FormatException("Missing 'name' parameter in pairing URI.");
        }

        if (!query.TryGetValue("port", out string? portStr) || !int.TryParse(portStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int port))
        {
            throw new FormatException("Missing or invalid 'port' parameter in pairing URI.");
        }

        if (!query.TryGetValue("pk", out string? pk))
        {
            throw new FormatException("Missing 'pk' parameter in pairing URI.");
        }

        if (!query.TryGetValue("code", out string? code))
        {
            throw new FormatException("Missing 'code' parameter in pairing URI.");
        }

        var payload = new PairingQrPayload(v, id, name, port, pk, code);
        ValidatePairingPayload(payload);
        return payload;
    }

    public static void ValidatePairingPayload(PairingQrPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (payload.V != ProtocolVersion)
        {
            throw new FormatException($"Unsupported pairing QR version '{payload.V}'.");
        }

        if (!LowercaseUuidRegex().IsMatch(payload.Id))
        {
            throw new FormatException($"Pairing 'id' must be lowercase canonical UUID, got '{payload.Id}'.");
        }

        if (string.IsNullOrWhiteSpace(payload.Name) || payload.Name.Length > 64)
        {
            throw new FormatException("Pairing 'name' must be 1..64 characters.");
        }

        if (payload.Port is < 1 or > 65535)
        {
            throw new FormatException($"Pairing 'port' out of range (1..65535): {payload.Port}.");
        }

        byte[] pkBytes;
        try
        {
            pkBytes = Convert.FromBase64String(payload.Pk);
        }
        catch (FormatException ex)
        {
            throw new FormatException("Pairing 'pk' is not valid Base64.", ex);
        }

        if (pkBytes.Length != KeySizeBytes || IsAllZero(pkBytes))
        {
            throw new FormatException("Pairing 'pk' must decode to 32 non-zero X25519 bytes.");
        }

        if (!SixDigitCodeRegex().IsMatch(payload.Code))
        {
            throw new FormatException($"Pairing 'code' must be exactly 6 digits, got '{payload.Code}'.");
        }
    }

    public static string ComputeChunkSha256Hex(ReadOnlySpan<byte> chunkBytes)
    {
        return Convert.ToHexString(SHA256.HashData(chunkBytes)).ToLowerInvariant();
    }

    public static byte[] ComputeChunkHmacSha256(ReadOnlySpan<byte> sessionKey, ReadOnlySpan<byte> data)
    {
        if (sessionKey.Length != KeySizeBytes)
        {
            throw new ArgumentException($"Session key must be {KeySizeBytes} bytes.", nameof(sessionKey));
        }

        return HMACSHA256.HashData(sessionKey, data);
    }

    public static string ComputeChunkHmacSha256Hex(ReadOnlySpan<byte> sessionKey, ReadOnlySpan<byte> data)
    {
        return Convert.ToHexString(ComputeChunkHmacSha256(sessionKey, data)).ToLowerInvariant();
    }

    public static string ComputeChunkHeaderHmacSha256Hex(
        ReadOnlySpan<byte> sessionKey,
        string deviceId,
        string transferId,
        string fileId,
        long offset,
        string chunkSha256Hex)
    {
        string canonical = string.Create(
            CultureInfo.InvariantCulture,
            $"{deviceId}|{transferId}|{fileId}|{offset}|{chunkSha256Hex}");
        return ComputeChunkHmacSha256Hex(sessionKey, Encoding.UTF8.GetBytes(canonical));
    }

    public static bool VerifyChunkHmacSha256Hex(
        ReadOnlySpan<byte> sessionKey,
        ReadOnlySpan<byte> data,
        string expectedSignatureHex)
    {
        if (string.IsNullOrWhiteSpace(expectedSignatureHex) || expectedSignatureHex.Length != 64)
        {
            return false;
        }

        byte[] expectedBytes;
        try
        {
            expectedBytes = Convert.FromHexString(expectedSignatureHex);
        }
        catch (FormatException)
        {
            return false;
        }

        byte[] actual = ComputeChunkHmacSha256(sessionKey, data);
        return CryptographicOperations.FixedTimeEquals(actual, expectedBytes);
    }

    private static BigInteger ModP(BigInteger value)
    {
        BigInteger rem = value % Curve25519Prime;
        return rem.Sign < 0 ? rem + Curve25519Prime : rem;
    }

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex LowercaseUuidRegex();

    [GeneratedRegex("^[0-9]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex SixDigitCodeRegex();
}
