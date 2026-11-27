// CryptoEngine.cs — X25519 ECDH key exchange + AES-256-GCM authenticated encryption.
// Uses Portable.BouncyCastle (Org.BouncyCastle.*).

using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Ecosys.Core.Security
{
    /// <summary>
    /// All cryptographic operations required by the Ecosys protocol:
    /// X25519 key exchange and AES-256-GCM authenticated encryption/decryption.
    /// </summary>
    public static class CryptoEngine
    {
        // AES-GCM parameters
        private const int NonceSizeBytes  = 12;   // 96-bit nonce (NIST recommended for GCM)
        private const int TagSizeBytes    = 16;   // 128-bit authentication tag
        private const int KeySizeBytes    = 32;   // 256-bit AES key

        private static readonly SecureRandom _rng = new();

        // ─── Key generation ───────────────────────────────────────────────────

        /// <summary>
        /// Generates a fresh X25519 key pair.
        /// </summary>
        /// <returns>
        /// A tuple of <c>(privateKey, publicKey)</c> where each is a 32-byte raw scalar/u-coordinate.
        /// </returns>
        public static (byte[] PrivateKey, byte[] PublicKey) GenerateKeyPair()
        {
            var generator = new X25519KeyPairGenerator();
            generator.Init(new X25519KeyGenerationParameters(_rng));
            AsymmetricCipherKeyPair keyPair = generator.GenerateKeyPair();

            byte[] privateKey = new byte[32];
            byte[] publicKey  = new byte[32];

            ((X25519PrivateKeyParameters)keyPair.Private).Encode(privateKey, 0);
            ((X25519PublicKeyParameters)keyPair.Public).Encode(publicKey, 0);

            return (privateKey, publicKey);
        }

        // ─── ECDH ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Performs an X25519 Diffie-Hellman exchange and returns the 32-byte shared secret.
        /// The secret is then hashed with SHA-256 so it is suitable as an AES key.
        /// </summary>
        /// <param name="ourPrivateKey">Our 32-byte X25519 private key scalar.</param>
        /// <param name="theirPublicKey">Their 32-byte X25519 public key u-coordinate.</param>
        /// <returns>32-byte AES-256 key derived from the shared point.</returns>
        public static byte[] DeriveSharedSecret(byte[] ourPrivateKey, byte[] theirPublicKey)
        {
            if (ourPrivateKey is null || ourPrivateKey.Length != 32)
                throw new ArgumentException("Private key must be 32 bytes.", nameof(ourPrivateKey));
            if (theirPublicKey is null || theirPublicKey.Length != 32)
                throw new ArgumentException("Public key must be 32 bytes.", nameof(theirPublicKey));

            var privParams = new X25519PrivateKeyParameters(ourPrivateKey, 0);
            var pubParams  = new X25519PublicKeyParameters(theirPublicKey, 0);

            var agreement = new X25519Agreement();
            agreement.Init(privParams);

            byte[] rawSecret = new byte[agreement.AgreementSize]; // 32 bytes
            agreement.CalculateAgreement(pubParams, rawSecret, 0);

            // Hash the raw DH output to produce a uniform AES-256 key
            return SHA256.HashData(rawSecret);
        }

        // ─── AES-256-GCM encryption ───────────────────────────────────────────

        /// <summary>
        /// Encrypts <paramref name="plaintext"/> with AES-256-GCM.
        /// </summary>
        /// <param name="key">32-byte AES key (derived via <see cref="DeriveSharedSecret"/>).</param>
        /// <param name="plaintext">Plaintext bytes to encrypt.</param>
        /// <returns>
        /// Wire bytes: <c>nonce (12) || ciphertext (N) || tag (16)</c>.
        /// </returns>
        public static byte[] Encrypt(byte[] key, byte[] plaintext)
        {
            if (key is null || key.Length != KeySizeBytes)
                throw new ArgumentException($"Key must be {KeySizeBytes} bytes.", nameof(key));
            if (plaintext is null) throw new ArgumentNullException(nameof(plaintext));

            byte[] nonce = new byte[NonceSizeBytes];
            _rng.NextBytes(nonce);

            var cipher = new GcmBlockCipher(new AesEngine());
            var parameters = new AeadParameters(
                new KeyParameter(key),
                TagSizeBytes * 8,   // tag length in bits
                nonce);

            cipher.Init(forEncryption: true, parameters);

            // Output size = ciphertext length + tag length
            byte[] output = new byte[cipher.GetOutputSize(plaintext.Length)];
            int len = cipher.ProcessBytes(plaintext, 0, plaintext.Length, output, 0);
            cipher.DoFinal(output, len);

            // Prepend nonce: [nonce | ciphertext+tag]
            byte[] result = new byte[NonceSizeBytes + output.Length];
            Buffer.BlockCopy(nonce, 0, result, 0, NonceSizeBytes);
            Buffer.BlockCopy(output, 0, result, NonceSizeBytes, output.Length);
            return result;
        }

        /// <summary>
        /// Decrypts ciphertext produced by <see cref="Encrypt"/>.
        /// </summary>
        /// <param name="key">32-byte AES key.</param>
        /// <param name="ciphertext">
        /// Wire bytes: <c>nonce (12) || ciphertext (N) || tag (16)</c>.
        /// </param>
        /// <returns>Original plaintext bytes.</returns>
        /// <exception cref="InvalidCipherTextException">
        /// Thrown when the authentication tag is invalid (tampered data).
        /// </exception>
        public static byte[] Decrypt(byte[] key, byte[] ciphertext)
        {
            if (key is null || key.Length != KeySizeBytes)
                throw new ArgumentException($"Key must be {KeySizeBytes} bytes.", nameof(key));
            if (ciphertext is null || ciphertext.Length < NonceSizeBytes + TagSizeBytes)
                throw new ArgumentException("Ciphertext is too short.", nameof(ciphertext));

            byte[] nonce = new byte[NonceSizeBytes];
            Buffer.BlockCopy(ciphertext, 0, nonce, 0, NonceSizeBytes);

            int encLen = ciphertext.Length - NonceSizeBytes;
            byte[] enc = new byte[encLen];
            Buffer.BlockCopy(ciphertext, NonceSizeBytes, enc, 0, encLen);

            var cipher = new GcmBlockCipher(new AesEngine());
            var parameters = new AeadParameters(
                new KeyParameter(key),
                TagSizeBytes * 8,
                nonce);

            cipher.Init(forEncryption: false, parameters);

            byte[] plaintext = new byte[cipher.GetOutputSize(encLen)];
            int len = cipher.ProcessBytes(enc, 0, encLen, plaintext, 0);
            cipher.DoFinal(plaintext, len);   // throws InvalidCipherTextException on tag mismatch
            return plaintext;
        }

        // ─── Convenience overloads operating on strings ───────────────────────

        /// <summary>Encrypts a UTF-8 string and returns the wire bytes.</summary>
        public static byte[] EncryptString(byte[] key, string plaintext)
            => Encrypt(key, Encoding.UTF8.GetBytes(plaintext));

        /// <summary>Decrypts wire bytes and returns a UTF-8 string.</summary>
        public static string DecryptString(byte[] key, byte[] ciphertext)
            => Encoding.UTF8.GetString(Decrypt(key, ciphertext));

        // ─── QR pairing helpers ───────────────────────────────────────────────

        /// <summary>
        /// Builds the QR-code payload string for a pairing screen.
        /// Format: URL-safe base64url JSON → <c>{"pk":"...","name":"...","v":1}</c>
        /// </summary>
        /// <param name="publicKey">32-byte raw X25519 public key.</param>
        /// <param name="deviceName">Human-readable device name shown to the peer.</param>
        public static string GenerateQrPairingString(byte[] publicKey, string deviceName)
        {
            string pkBase64 = Convert.ToBase64String(publicKey);
            return Ecosys.Shared.EcosysJson.BuildQrPairingString(pkBase64, deviceName);
        }

        /// <summary>
        /// Parses a QR pairing string back into its components.
        /// </summary>
        public static (byte[] PublicKey, string DeviceName) ParseQrPairingString(string qr)
        {
            var (pkBase64, name, version) = Ecosys.Shared.EcosysJson.ParseQrPairingString(qr);
            if (version != 1)
                throw new NotSupportedException($"Unsupported QR pairing version: {version}");
            byte[] pk = Convert.FromBase64String(pkBase64);
            return (pk, name);
        }

        // ─── Utility ──────────────────────────────────────────────────────────

        /// <summary>Returns a cryptographically random 16-byte (128-bit) device ID as a hex string.</summary>
        public static string GenerateDeviceId()
        {
            byte[] id = new byte[16];
            _rng.NextBytes(id);
            return Convert.ToHexString(id).ToLowerInvariant();
        }

        /// <summary>Constant-time byte array comparison to prevent timing attacks.</summary>
        public static bool ConstantTimeEquals(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }
}
