using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Ecosys.Core.Crypto;
using Ecosys.Core.Protocol;
using Xunit;

namespace Ecosys.Core.Tests;

public sealed class CryptoVectorsTests
{
    private sealed record CryptoVectorsDocument(
        [property: JsonPropertyName("rfc7748_section6_1")] Rfc7748Section61 Rfc7748Section61,
        [property: JsonPropertyName("rfc7748_section5_2_vec1")] Rfc7748Section52Vec1 Rfc7748Section52Vec1,
        [property: JsonPropertyName("invalid_low_order_public_key_b64")] string InvalidLowOrderPublicKeyB64,
        [property: JsonPropertyName("hkdf_sha256")] HkdfVector HkdfSha256,
        [property: JsonPropertyName("aes_256_gcm_envelope_v1")] AesGcmEnvelopeVector Aes256GcmEnvelopeV1);

    private sealed record Rfc7748Section61(
        [property: JsonPropertyName("alicePrivateHex")] string AlicePrivateHex,
        [property: JsonPropertyName("alicePublicHex")] string AlicePublicHex,
        [property: JsonPropertyName("alicePublicB64")] string AlicePublicB64,
        [property: JsonPropertyName("bobPrivateHex")] string BobPrivateHex,
        [property: JsonPropertyName("bobPublicHex")] string BobPublicHex,
        [property: JsonPropertyName("bobPublicB64")] string BobPublicB64,
        [property: JsonPropertyName("sharedSecretHex")] string SharedSecretHex);

    private sealed record Rfc7748Section52Vec1(
        [property: JsonPropertyName("scalarHex")] string ScalarHex,
        [property: JsonPropertyName("uCoordHex")] string UCoordHex,
        [property: JsonPropertyName("expectedOutputHex")] string ExpectedOutputHex);

    private sealed record HkdfVector(
        [property: JsonPropertyName("sharedSecretHex")] string SharedSecretHex,
        [property: JsonPropertyName("saltUtf8")] string SaltUtf8,
        [property: JsonPropertyName("deviceIdA")] string DeviceIdA,
        [property: JsonPropertyName("deviceIdB")] string DeviceIdB,
        [property: JsonPropertyName("expectedInfoUtf8")] string ExpectedInfoUtf8,
        [property: JsonPropertyName("expectedSessionKeyHex")] string ExpectedSessionKeyHex,
        [property: JsonPropertyName("expectedSessionKeyB64")] string ExpectedSessionKeyB64);

    private sealed record AesGcmEnvelopeVector(
        [property: JsonPropertyName("sessionKeyHex")] string SessionKeyHex,
        [property: JsonPropertyName("version")] int Version,
        [property: JsonPropertyName("msgId")] string MsgId,
        [property: JsonPropertyName("senderDeviceId")] string SenderDeviceId,
        [property: JsonPropertyName("timestampMs")] long TimestampMs,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("expectedAadUtf8")] string ExpectedAadUtf8,
        [property: JsonPropertyName("nonceB64")] string NonceB64,
        [property: JsonPropertyName("plaintextUtf8")] string PlaintextUtf8,
        [property: JsonPropertyName("expectedCiphertextPlusTagHex")] string ExpectedCiphertextPlusTagHex,
        [property: JsonPropertyName("expectedCiphertextPlusTagB64")] string ExpectedCiphertextPlusTagB64);

    private static readonly CryptoVectorsDocument Vectors = TestVectorLoader.LoadJson<CryptoVectorsDocument>("crypto_vectors.json");

    [Fact]
    public void X25519_Rfc7748_Section6_1_MatchesCanonicalVectors()
    {
        byte[] alicePriv = Convert.FromHexString(Vectors.Rfc7748Section61.AlicePrivateHex);
        byte[] bobPriv = Convert.FromHexString(Vectors.Rfc7748Section61.BobPrivateHex);

        byte[] alicePub = EcosysCrypto.DeriveX25519PublicKey(alicePriv);
        byte[] bobPub = EcosysCrypto.DeriveX25519PublicKey(bobPriv);

        Assert.Equal(Vectors.Rfc7748Section61.AlicePublicHex, Convert.ToHexString(alicePub).ToLowerInvariant());
        Assert.Equal(Vectors.Rfc7748Section61.AlicePublicB64, Convert.ToBase64String(alicePub));
        Assert.Equal(Vectors.Rfc7748Section61.BobPublicHex, Convert.ToHexString(bobPub).ToLowerInvariant());
        Assert.Equal(Vectors.Rfc7748Section61.BobPublicB64, Convert.ToBase64String(bobPub));

        byte[] sharedAB = EcosysCrypto.ComputeX25519SharedSecret(alicePriv, bobPub);
        byte[] sharedBA = EcosysCrypto.ComputeX25519SharedSecret(bobPriv, alicePub);

        Assert.Equal(Vectors.Rfc7748Section61.SharedSecretHex, Convert.ToHexString(sharedAB).ToLowerInvariant());
        Assert.Equal(sharedAB, sharedBA);
    }

    [Fact]
    public void X25519_Rfc7748_Section5_2_Vector1_Matches()
    {
        byte[] scalar = Convert.FromHexString(Vectors.Rfc7748Section52Vec1.ScalarHex);
        byte[] uCoord = Convert.FromHexString(Vectors.Rfc7748Section52Vec1.UCoordHex);

        byte[] actual = EcosysCrypto.ComputeX25519SharedSecret(scalar, uCoord);
        Assert.Equal(Vectors.Rfc7748Section52Vec1.ExpectedOutputHex, Convert.ToHexString(actual).ToLowerInvariant());
    }

    [Fact]
    public void X25519_RejectsAllZeroAndLowOrderPublicKeys()
    {
        X25519KeyPair local = EcosysCrypto.GenerateX25519KeyPair();
        byte[] allZeroPub = Convert.FromBase64String(Vectors.InvalidLowOrderPublicKeyB64);

        Assert.Throws<CryptographicException>(() => EcosysCrypto.ComputeX25519SharedSecret(local.PrivateKey, allZeroPub));

        // Curve25519 low-order point u = 1 (little-endian)
        byte[] orderOnePoint = new byte[32];
        orderOnePoint[0] = 1;
        Assert.Throws<CryptographicException>(() => EcosysCrypto.ComputeX25519SharedSecret(local.PrivateKey, orderOnePoint));
    }

    [Fact]
    public void HkdfSha256_MatchesCanonicalVector_AndIsOrderAndCaseInvariant()
    {
        byte[] sharedSecret = Convert.FromHexString(Vectors.HkdfSha256.SharedSecretHex);

        byte[] infoBytes = EcosysCrypto.BuildCanonicalPairInfo(Vectors.HkdfSha256.DeviceIdA, Vectors.HkdfSha256.DeviceIdB);
        Assert.Equal(Vectors.HkdfSha256.ExpectedInfoUtf8, Encoding.UTF8.GetString(infoBytes));

        byte[] keyAB = EcosysCrypto.DeriveSessionKey(sharedSecret, Vectors.HkdfSha256.DeviceIdA, Vectors.HkdfSha256.DeviceIdB);
        byte[] keyBA = EcosysCrypto.DeriveSessionKey(sharedSecret, Vectors.HkdfSha256.DeviceIdB, Vectors.HkdfSha256.DeviceIdA);

        Assert.Equal(Vectors.HkdfSha256.ExpectedSessionKeyHex, Convert.ToHexString(keyAB).ToLowerInvariant());
        Assert.Equal(Vectors.HkdfSha256.ExpectedSessionKeyB64, Convert.ToBase64String(keyAB));
        Assert.Equal(keyAB, keyBA);

        // Verify case-insensitive + trim normalization with hex letters a-f/A-F
        const string lowerHexId = "550e8400-e29b-41d4-a716-446655440000";
        const string upperHexId = " 550E8400-E29B-41D4-A716-446655440000 ";
        byte[] keyMixed1 = EcosysCrypto.DeriveSessionKey(sharedSecret, lowerHexId, Vectors.HkdfSha256.DeviceIdA);
        byte[] keyMixed2 = EcosysCrypto.DeriveSessionKey(sharedSecret, Vectors.HkdfSha256.DeviceIdA.ToUpperInvariant(), upperHexId);
        Assert.Equal(keyMixed1, keyMixed2);
    }

    [Fact]
    public void Aes256Gcm_EnvelopeVector_MatchesByteForByte_AndRejectsTampering()
    {
        AesGcmEnvelopeVector vec = Vectors.Aes256GcmEnvelopeV1;
        byte[] key = Convert.FromHexString(vec.SessionKeyHex);
        byte[] nonce = Convert.FromBase64String(vec.NonceB64);
        byte[] aad = EcosysEnvelope.BuildCanonicalAad(vec.Version, vec.MsgId, vec.SenderDeviceId, vec.TimestampMs, vec.Type);

        Assert.Equal(vec.ExpectedAadUtf8, Encoding.UTF8.GetString(aad));

        byte[] plaintext = Encoding.UTF8.GetBytes(vec.PlaintextUtf8);
        byte[] encrypted = EcosysCrypto.EncryptAesGcm(key, nonce, plaintext, aad);

        Assert.Equal(vec.ExpectedCiphertextPlusTagHex, Convert.ToHexString(encrypted).ToLowerInvariant());
        Assert.Equal(vec.ExpectedCiphertextPlusTagB64, Convert.ToBase64String(encrypted));

        byte[] decrypted = EcosysCrypto.DecryptAesGcm(key, nonce, encrypted, aad);
        Assert.Equal(vec.PlaintextUtf8, Encoding.UTF8.GetString(decrypted));

        // Tamper ciphertext byte
        byte[] tamperedCipher = (byte[])encrypted.Clone();
        tamperedCipher[0] ^= 0xFF;
        Assert.ThrowsAny<CryptographicException>(() => EcosysCrypto.DecryptAesGcm(key, nonce, tamperedCipher, aad));

        // Tamper tag byte
        byte[] tamperedTag = (byte[])encrypted.Clone();
        tamperedTag[^1] ^= 0x01;
        Assert.ThrowsAny<CryptographicException>(() => EcosysCrypto.DecryptAesGcm(key, nonce, tamperedTag, aad));

        // Tamper nonce byte
        byte[] tamperedNonce = (byte[])nonce.Clone();
        tamperedNonce[0] ^= 0x01;
        Assert.ThrowsAny<CryptographicException>(() => EcosysCrypto.DecryptAesGcm(key, tamperedNonce, encrypted, aad));

        // Tamper AAD byte
        byte[] tamperedAad = (byte[])aad.Clone();
        tamperedAad[^1] ^= 0x01;
        Assert.ThrowsAny<CryptographicException>(() => EcosysCrypto.DecryptAesGcm(key, nonce, encrypted, tamperedAad));
    }
}
