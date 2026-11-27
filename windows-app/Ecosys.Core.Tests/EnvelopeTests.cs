using System.Security.Cryptography;
using System.Text.Json;
using Ecosys.Core.Crypto;
using Ecosys.Core.Protocol;
using Xunit;

namespace Ecosys.Core.Tests;

public sealed class EnvelopeTests
{
    private static byte[] CreateTestSessionKey()
    {
        X25519KeyPair a = EcosysCrypto.GenerateX25519KeyPair();
        X25519KeyPair b = EcosysCrypto.GenerateX25519KeyPair();
        byte[] secret = EcosysCrypto.ComputeX25519SharedSecret(a.PrivateKey, b.PublicKey);
        return EcosysCrypto.DeriveSessionKey(
            secret,
            "11111111-1111-4111-8111-111111111111",
            "22222222-2222-4222-8222-222222222222");
    }

    [Fact]
    public void SealAndOpen_AllFourteenMessageTypes_RoundTripCleanly()
    {
        byte[] key = CreateTestSessionKey();
        string senderId = "11111111-1111-4111-8111-111111111111";
        long nowMs = 1764180000000;

        AssertRoundTrip(key, senderId, nowMs, EcosysMessageTypes.PairHello,
            new PairHelloPayload(senderId, "Daksh PC", "Windows", "hSDwCYkwp1R0i33ctD73Wg2/Og0mOBr066SpjqqbTmo=", "004812", 1));

        AssertRoundTrip(key, senderId, nowMs, EcosysMessageTypes.PairConfirm,
            new PairConfirmPayload("22222222-2222-4222-8222-222222222222", "Daksh iPhone", "iOS", "3p7bfXt9wbTTW2HC7OQ1Nz+DQ8hbeGdNrfx+FG+IK08=", true));

        AssertRoundTrip(key, senderId, nowMs, EcosysMessageTypes.Ping,
            new PingPayload(42, nowMs, "pong"));

        AssertRoundTrip(key, senderId, nowMs, EcosysMessageTypes.StatusUpdate,
            new StatusUpdatePayload(87, true, "Work", false, "1.0.0"));

        AssertRoundTrip(key, senderId, nowMs, EcosysMessageTypes.AirDropOffer,
            new AirDropOfferPayload("tx-1", true, 1024, [new TransferFileDescriptor("f1", "photo.jpg", "image/jpeg", 1024, new string('a', 64))]));

        AssertRoundTrip(key, senderId, nowMs, EcosysMessageTypes.AirDropAck,
            new AirDropAckPayload("tx-1", true, null, new Dictionary<string, long> { ["f1"] = 0 }));

        AssertRoundTrip(key, senderId, nowMs, EcosysMessageTypes.AirDropCancel,
            new AirDropCancelPayload("tx-1", "user_cancelled"));

        AssertRoundTrip(key, senderId, nowMs, EcosysMessageTypes.HandoffOpen,
            new HandoffOpenPayload("url", "https://example.com", "Example"));

        AssertRoundTrip(key, senderId, nowMs, EcosysMessageTypes.ClipboardSync,
            new ClipboardSyncPayload("chg-1", "text/plain", "hello clipboard", null, senderId, nowMs));

        AssertRoundTrip(key, senderId, nowMs, EcosysMessageTypes.FocusSync,
            new FocusSyncPayload(true, "Do Not Disturb", "Windows", nowMs));

        AssertRoundTrip(key, senderId, nowMs, EcosysMessageTypes.ScanRequest,
            new ScanRequestPayload("scan-1", "Documents", true, "pdf"));

        AssertRoundTrip(key, senderId, nowMs, EcosysMessageTypes.ScanResult,
            new ScanResultPayload("scan-1", true, "application/pdf", "tx-scan-1"));

        AssertRoundTrip(key, senderId, nowMs, EcosysMessageTypes.SketchRequest,
            new SketchRequestPayload("sketch-1", true, "png"));

        AssertRoundTrip(key, senderId, nowMs, EcosysMessageTypes.SketchResult,
            new SketchResultPayload("sketch-1", false, null, null, null, "cancelled"));
    }

    [Fact]
    public void Envelope_JsonUsesExactCamelCaseProperties()
    {
        byte[] key = CreateTestSessionKey();
        string msgId = "550e8400-e29b-41d4-a716-446655440000";
        EcosysEnvelope env = EcosysEnvelope.Seal(
            new PingPayload(1, 1764180000000, "hi"),
            msgId,
            "11111111-1111-4111-8111-111111111111",
            1764180000000,
            EcosysMessageTypes.Ping,
            key);

        using JsonDocument doc = JsonDocument.Parse(env.ToJson());
        JsonElement root = doc.RootElement;
        string[] expectedKeys = ["version", "msgId", "senderDeviceId", "timestampMs", "type", "nonce", "ciphertext"];
        foreach (string k in expectedKeys)
        {
            Assert.True(root.TryGetProperty(k, out _), $"Missing property '{k}'.");
        }

        Assert.Equal(expectedKeys.Length, root.EnumerateObject().Count());
    }

    [Fact]
    public void Envelope_RejectsInvalidHeadersAndTamperedMetadata()
    {
        byte[] key = CreateTestSessionKey();
        string validMsgId = "550e8400-e29b-41d4-a716-446655440000";

        Assert.Throws<ArgumentException>(() =>
            EcosysEnvelope.Seal(new PingPayload(1, 0), validMsgId, "bad|device", 0, EcosysMessageTypes.Ping, key));

        Assert.Throws<ArgumentException>(() =>
            EcosysEnvelope.Seal(new PingPayload(1, 0), validMsgId, "dev-1", 0, "unknown.type", key));

        Assert.Throws<ArgumentException>(() =>
            EcosysEnvelope.Seal(new PingPayload(1, 0), validMsgId.ToUpperInvariant(), "dev-1", 0, EcosysMessageTypes.Ping, key));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            EcosysEnvelope.BuildCanonicalAad(2, validMsgId, "dev-1", 0, EcosysMessageTypes.Ping));

        EcosysEnvelope valid = EcosysEnvelope.Seal(
            new PingPayload(1, 100, "ok"),
            validMsgId,
            "dev-1",
            100,
            EcosysMessageTypes.Ping,
            key);

        // Tampering timestampMs breaks AAD authentication
        EcosysEnvelope tamperedTimestamp = valid with { TimestampMs = 101 };
        Assert.ThrowsAny<CryptographicException>(() => tamperedTimestamp.Open<PingPayload>(key));

        // Non-12B nonce rejected
        EcosysEnvelope badNonce = valid with { Nonce = Convert.ToBase64String(new byte[8]) };
        Assert.ThrowsAny<CryptographicException>(() => badNonce.Open<PingPayload>(key));
    }

    private static void AssertRoundTrip<T>(
        byte[] key,
        string senderId,
        long timestampMs,
        string type,
        T payload)
    {
        string msgId = Guid.NewGuid().ToString("D").ToLowerInvariant();
        EcosysEnvelope env = EcosysEnvelope.Seal(payload, msgId, senderId, timestampMs, type, key);
        string json = env.ToJson();
        EcosysEnvelope parsed = EcosysEnvelope.FromJson(json);
        T opened = parsed.Open<T>(key);
        Assert.Equal(
            JsonSerializer.Serialize(payload, ProtocolJson.Options),
            JsonSerializer.Serialize(opened, ProtocolJson.Options));
    }
}
