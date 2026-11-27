// CryptoEngine.swift
// Ecosys iOS App
// All cryptographic operations using Apple's native CryptoKit framework.

import Foundation
import CryptoKit

final class CryptoEngine {

    // MARK: - Key pair generation

    /// Generates a new Curve25519 key agreement key pair.
    static func generateKeyPair() -> (privateKey: Curve25519.KeyAgreement.PrivateKey,
                                       publicKey: Curve25519.KeyAgreement.PublicKey) {
        let privateKey = Curve25519.KeyAgreement.PrivateKey()
        return (privateKey, privateKey.publicKey)
    }

    // MARK: - Shared key derivation

    /// Performs ECDH with HKDF to produce a 256-bit symmetric key.
    static func deriveSharedKey(
        ourPrivate: Curve25519.KeyAgreement.PrivateKey,
        theirPublic: Curve25519.KeyAgreement.PublicKey
    ) throws -> SymmetricKey {
        let sharedSecret = try ourPrivate.sharedSecretFromKeyAgreement(with: theirPublic)
        // Use HKDF-SHA256 with a fixed salt and info string matching the Windows side
        let salt = "EcosysKeyDerivation".data(using: .utf8)!
        let info = "EcosysAES256GCM".data(using: .utf8)!
        return sharedSecret.hkdfDerivedSymmetricKey(
            using: SHA256.self,
            salt: salt,
            sharedInfo: info,
            outputByteCount: 32
        )
    }

    // MARK: - AES-GCM encryption / decryption

    /// Encrypts `data` with AES-256-GCM and returns the combined (nonce + ciphertext + tag) bytes.
    static func encrypt(data: Data, using key: SymmetricKey) throws -> Data {
        let sealedBox = try AES.GCM.seal(data, using: key)
        guard let combined = sealedBox.combined else {
            throw CryptoEngineError.sealFailed
        }
        return combined
    }

    /// Decrypts `data` (combined nonce + ciphertext + tag) with AES-256-GCM.
    static func decrypt(data: Data, using key: SymmetricKey) throws -> Data {
        let sealedBox = try AES.GCM.SealedBox(combined: data)
        return try AES.GCM.open(sealedBox, using: key)
    }

    // MARK: - Convenience: encrypt/decrypt String

    static func encryptString(_ string: String, using key: SymmetricKey) throws -> Data {
        guard let data = string.data(using: .utf8) else {
            throw CryptoEngineError.encodingError
        }
        return try encrypt(data: data, using: key)
    }

    static func decryptToString(_ data: Data, using key: SymmetricKey) throws -> String {
        let decrypted = try decrypt(data: data, using: key)
        guard let string = String(data: decrypted, encoding: .utf8) else {
            throw CryptoEngineError.decodingError
        }
        return string
    }

    // MARK: - QR payload generation

    /// Generates a URL-safe Base64 string containing the public key and device name.
    /// Format: ecosys://pair?pk=<base64>&name=<percent-encoded>
    static func generateQrPayload(
        publicKey: Curve25519.KeyAgreement.PublicKey,
        deviceName: String
    ) -> String {
        let pkBase64 = publicKey.rawRepresentation.base64EncodedString()
        let encodedName = deviceName.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? deviceName
        return "ecosys://pair?pk=\(pkBase64)&name=\(encodedName)"
    }

    // MARK: - Public key serialization helpers

    static func publicKeyToBase64(_ key: Curve25519.KeyAgreement.PublicKey) -> String {
        key.rawRepresentation.base64EncodedString()
    }

    static func publicKeyFromBase64(_ base64: String) throws -> Curve25519.KeyAgreement.PublicKey {
        guard let data = Data(base64Encoded: base64) else {
            throw CryptoEngineError.invalidBase64
        }
        return try Curve25519.KeyAgreement.PublicKey(rawRepresentation: data)
    }

    // MARK: - Hashing

    static func sha256(data: Data) -> String {
        let digest = SHA256.hash(data: data)
        return digest.map { String(format: "%02x", $0) }.joined()
    }

    // MARK: - Random token

    static func secureRandomToken(byteCount: Int = 16) -> Data {
        var bytes = [UInt8](repeating: 0, count: byteCount)
        _ = SecRandomCopyBytes(kSecRandomDefault, byteCount, &bytes)
        return Data(bytes)
    }
}

// MARK: - Errors

enum CryptoEngineError: LocalizedError {
    case sealFailed
    case encodingError
    case decodingError
    case invalidBase64
    case invalidKeyData

    var errorDescription: String? {
        switch self {
        case .sealFailed:       return "AES-GCM sealing failed: combined data unavailable."
        case .encodingError:    return "Failed to encode string to UTF-8 data."
        case .decodingError:    return "Failed to decode decrypted data as UTF-8 string."
        case .invalidBase64:    return "Invalid Base64-encoded key data."
        case .invalidKeyData:   return "Invalid raw key data."
        }
    }
}
