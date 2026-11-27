using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Parameters;

namespace Ecosys.Core.Crypto;

public sealed record X25519KeyPair(byte[] PrivateKey, byte[] PublicKey);

public static class EcosysCrypto
{
    public const int KeyLength = 32;
    public const int X25519KeyLength = KeyLength;
    public const int AesKeyLength = KeyLength;
    public const int NonceLength = 12;
    public const int AesNonceLength = NonceLength;
    public const int TagLength = 16;
    public const int AesTagLength = TagLength;

    private static ReadOnlySpan<byte> HkdfSalt => "ecosys-v1"u8;

    public static X25519KeyPair GenerateX25519KeyPair()
    {
        var privateKey = new byte[X25519KeyLength];
        RandomNumberGenerator.Fill(privateKey);
        var publicKey = DeriveX25519PublicKey(privateKey);
        return new X25519KeyPair(privateKey, publicKey);
    }

    public static byte[] DeriveX25519PublicKey(ReadOnlySpan<byte> privateKey32)
    {
        if (privateKey32.Length != X25519KeyLength)
        {
            throw new ArgumentException($"X25519 private key must be exactly {X25519KeyLength} bytes.", nameof(privateKey32));
        }

        var privParams = new X25519PrivateKeyParameters(privateKey32.ToArray(), 0);
        return privParams.GeneratePublicKey().GetEncoded();
    }

    public static byte[] ComputeX25519SharedSecret(ReadOnlySpan<byte> privateKey32, ReadOnlySpan<byte> peerPublicKey32)
    {
        if (privateKey32.Length != X25519KeyLength)
        {
            throw new ArgumentException($"X25519 private key must be exactly {X25519KeyLength} bytes.", nameof(privateKey32));
        }

        if (peerPublicKey32.Length != X25519KeyLength)
        {
            throw new ArgumentException($"X25519 peer public key must be exactly {X25519KeyLength} bytes.", nameof(peerPublicKey32));
        }

        if (AreAllZero(peerPublicKey32))
        {
            throw new CryptographicException("Peer X25519 public key is all zeros (low-order point rejected).");
        }

        var privParams = new X25519PrivateKeyParameters(privateKey32.ToArray(), 0);
        var pubParams = new X25519PublicKeyParameters(peerPublicKey32.ToArray(), 0);

        var agreement = new X25519Agreement();
        agreement.Init(privParams);

        var sharedSecret = new byte[agreement.AgreementSize];
        try
        {
            agreement.CalculateAgreement(pubParams, sharedSecret, 0);
        }
        catch (InvalidOperationException ex)
        {
            CryptographicOperations.ZeroMemory(sharedSecret);
            throw new CryptographicException("X25519 key agreement rejected low-order public key.", ex);
        }

        if (AreAllZero(sharedSecret))
        {
            CryptographicOperations.ZeroMemory(sharedSecret);
            throw new CryptographicException("X25519 key agreement resulted in an all-zero shared secret.");
        }

        return sharedSecret;
    }

    public static byte[] BuildCanonicalPairInfo(string deviceIdA, string deviceIdB)
    {
        if (string.IsNullOrWhiteSpace(deviceIdA))
        {
            throw new ArgumentException("Device ID A must be non-empty.", nameof(deviceIdA));
        }

        if (string.IsNullOrWhiteSpace(deviceIdB))
        {
            throw new ArgumentException("Device ID B must be non-empty.", nameof(deviceIdB));
        }

        var normA = deviceIdA.Trim().ToLowerInvariant();
        var normB = deviceIdB.Trim().ToLowerInvariant();

        var (first, second) = string.CompareOrdinal(normA, normB) <= 0
            ? (normA, normB)
            : (normB, normA);

        return Encoding.UTF8.GetBytes($"{first}|{second}");
    }

    public static byte[] DeriveSessionKey(ReadOnlySpan<byte> sharedSecret32, string deviceIdA, string deviceIdB)
    {
        if (sharedSecret32.Length != X25519KeyLength)
        {
            throw new ArgumentException($"Shared secret must be {X25519KeyLength} bytes.", nameof(sharedSecret32));
        }

        if (AreAllZero(sharedSecret32))
        {
            throw new CryptographicException("Cannot derive session key from an all-zero shared secret.");
        }

        var info = BuildCanonicalPairInfo(deviceIdA, deviceIdB);
        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            sharedSecret32.ToArray(),
            AesKeyLength,
            HkdfSalt.ToArray(),
            info);
    }

    public static byte[] EncryptAesGcm(
        ReadOnlySpan<byte> key32,
        ReadOnlySpan<byte> nonce12,
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> aad)
    {
        if (key32.Length != AesKeyLength)
        {
            throw new ArgumentException($"AES-256-GCM key must be {AesKeyLength} bytes.", nameof(key32));
        }

        if (nonce12.Length != AesNonceLength)
        {
            throw new ArgumentException($"AES-256-GCM nonce must be {AesNonceLength} bytes.", nameof(nonce12));
        }

        var output = new byte[plaintext.Length + AesTagLength];
        var ciphertextSpan = output.AsSpan(0, plaintext.Length);
        var tagSpan = output.AsSpan(plaintext.Length, AesTagLength);

        using var aes = new AesGcm(key32, AesTagLength);
        aes.Encrypt(nonce12, plaintext, ciphertextSpan, tagSpan, aad);
        return output;
    }

    public static byte[] DecryptAesGcm(
        ReadOnlySpan<byte> key32,
        ReadOnlySpan<byte> nonce12,
        ReadOnlySpan<byte> ciphertextPlusTag,
        ReadOnlySpan<byte> aad)
    {
        if (key32.Length != AesKeyLength)
        {
            throw new ArgumentException($"AES-256-GCM key must be {AesKeyLength} bytes.", nameof(key32));
        }

        if (nonce12.Length != AesNonceLength)
        {
            throw new ArgumentException($"AES-256-GCM nonce must be {AesNonceLength} bytes.", nameof(nonce12));
        }

        if (ciphertextPlusTag.Length < AesTagLength)
        {
            throw new CryptographicException($"Ciphertext+tag payload must be at least {AesTagLength} bytes.");
        }

        var cipherLen = ciphertextPlusTag.Length - AesTagLength;
        var ciphertextSpan = ciphertextPlusTag.Slice(0, cipherLen);
        var tagSpan = ciphertextPlusTag.Slice(cipherLen, AesTagLength);
        var plaintext = new byte[cipherLen];

        using var aes = new AesGcm(key32, AesTagLength);
        aes.Decrypt(nonce12, ciphertextSpan, tagSpan, plaintext, aad);
        return plaintext;
    }

    public static bool IsAllZero(ReadOnlySpan<byte> data) => AreAllZero(data);

    public static bool AreAllZero(ReadOnlySpan<byte> data)
    {
        byte acc = 0;
        for (int i = 0; i < data.Length; i++)
        {
            acc |= data[i];
        }
        return acc == 0;
    }
}
