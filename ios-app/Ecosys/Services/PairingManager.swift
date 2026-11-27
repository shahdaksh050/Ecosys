// PairingManager.swift
// Ecosys iOS App
// Manages device pairing state: QR generation, key exchange, Keychain storage.

import Foundation
import Security
import CryptoKit
import Observation

// MARK: - PairedDevice model

struct PairedDevice: Codable {
    let deviceName: String
    let sharedKeyData: Data
    let host: String
    let port: Int
    let pairedAt: Date
}

// MARK: - PairingManager

@Observable
final class PairingManager {

    // MARK: - Published state

    private(set) var pairedDevice: PairedDevice?
    private(set) var qrPayloadString: String = ""
    private(set) var isPairing: Bool = false
    private(set) var pairingError: String?

    // MARK: - Private crypto state

    private let privateKey: Curve25519.KeyAgreement.PrivateKey
    private let publicKey:  Curve25519.KeyAgreement.PublicKey

    // MARK: - Keychain constants

    private static let keychainService  = "com.ecosys.paireddevice"
    private static let keychainAccount  = "pairedDevice"

    // MARK: - Init

    init() {
        let kp = CryptoEngine.generateKeyPair()
        self.privateKey = kp.privateKey
        self.publicKey  = kp.publicKey

        // Try to restore existing pairing
        self.pairedDevice = Self.loadFromKeychain()
        self.qrPayloadString = Self.buildQrPayload(publicKey: kp.publicKey)
    }

    // MARK: - QR payload

    func generateQrPayload() -> String {
        qrPayloadString
    }

    private static func buildQrPayload(_ publicKey: Curve25519.KeyAgreement.PublicKey? = nil, pub: Curve25519.KeyAgreement.PublicKey? = nil) -> String {
        // Allow passing either argument
        let key = publicKey ?? pub!
        let deviceName = UIDevice.current.name
        return CryptoEngine.generateQrPayload(publicKey: key, deviceName: deviceName)
    }

    private static func buildQrPayload(publicKey: Curve25519.KeyAgreement.PublicKey) -> String {
        let deviceName = UIDevice.current.name
        return CryptoEngine.generateQrPayload(publicKey: publicKey, deviceName: deviceName)
    }

    // MARK: - Complete pairing

    /// Called after the Windows PC's public key is received (e.g., via QR scan or WebSocket).
    func completePairing(
        theirPublicKeyBase64: String,
        deviceName: String,
        host: String,
        port: Int
    ) throws {
        isPairing = true
        pairingError = nil
        defer { isPairing = false }

        let theirPublicKey = try CryptoEngine.publicKeyFromBase64(theirPublicKeyBase64)
        let sharedKey = try CryptoEngine.deriveSharedKey(ourPrivate: privateKey, theirPublic: theirPublicKey)
        let sharedKeyData = sharedKey.withUnsafeBytes { Data($0) }

        let device = PairedDevice(
            deviceName: deviceName,
            sharedKeyData: sharedKeyData,
            host: host,
            port: port,
            pairedAt: Date()
        )

        try Self.saveToKeychain(device)
        self.pairedDevice = device
    }

    // MARK: - Revoke pairing

    func revokePairing() {
        Self.deleteFromKeychain()
        pairedDevice = nil
    }

    // MARK: - Shared key convenience

    var sharedSymmetricKey: SymmetricKey? {
        guard let data = pairedDevice?.sharedKeyData else { return nil }
        return SymmetricKey(data: data)
    }

    // MARK: - Keychain

    private static func saveToKeychain(_ device: PairedDevice) throws {
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        let data = try encoder.encode(device)

        // Delete existing
        let deleteQuery: [CFString: Any] = [
            kSecClass:       kSecClassGenericPassword,
            kSecAttrService: keychainService,
            kSecAttrAccount: keychainAccount
        ]
        SecItemDelete(deleteQuery as CFDictionary)

        // Add new
        let addQuery: [CFString: Any] = [
            kSecClass:            kSecClassGenericPassword,
            kSecAttrService:      keychainService,
            kSecAttrAccount:      keychainAccount,
            kSecValueData:        data,
            kSecAttrAccessible:   kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        ]
        let status = SecItemAdd(addQuery as CFDictionary, nil)
        guard status == errSecSuccess else {
            throw PairingError.keychainWrite(status)
        }
    }

    private static func loadFromKeychain() -> PairedDevice? {
        let query: [CFString: Any] = [
            kSecClass:            kSecClassGenericPassword,
            kSecAttrService:      keychainService,
            kSecAttrAccount:      keychainAccount,
            kSecReturnData:       true,
            kSecMatchLimit:       kSecMatchLimitOne
        ]
        var result: AnyObject?
        let status = SecItemCopyMatching(query as CFDictionary, &result)
        guard status == errSecSuccess, let data = result as? Data else { return nil }

        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        return try? decoder.decode(PairedDevice.self, from: data)
    }

    private static func deleteFromKeychain() {
        let query: [CFString: Any] = [
            kSecClass:       kSecClassGenericPassword,
            kSecAttrService: keychainService,
            kSecAttrAccount: keychainAccount
        ]
        SecItemDelete(query as CFDictionary)
    }
}

// MARK: - Errors

enum PairingError: LocalizedError {
    case keychainWrite(OSStatus)
    case keychainRead(OSStatus)
    case invalidPublicKey
    case noPairedDevice

    var errorDescription: String? {
        switch self {
        case .keychainWrite(let s):  return "Keychain write failed (OSStatus \(s))."
        case .keychainRead(let s):   return "Keychain read failed (OSStatus \(s))."
        case .invalidPublicKey:      return "The provided public key data is invalid."
        case .noPairedDevice:        return "No paired device found."
        }
    }
}
