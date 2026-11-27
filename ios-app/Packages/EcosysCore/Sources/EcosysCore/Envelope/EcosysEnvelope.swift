import CryptoKit
import Foundation

public enum EcosysEnvelopeError: Error, Sendable, Equatable {
    case unsupportedVersion(Int)
    case invalidMsgId
    case invalidSenderDeviceId
    case negativeTimestamp
    case invalidBase64
    case invalidNonceLength
}

public struct EcosysEnvelope: Codable, Sendable, Equatable {
    public static let currentVersion = 1

    public let version: Int
    public let msgId: String
    public let senderDeviceId: String
    public let timestampMs: Int64
    public let type: EcosysMessageType
    public let nonce: String
    public let ciphertext: String

    public init(
        version: Int,
        msgId: String,
        senderDeviceId: String,
        timestampMs: Int64,
        type: EcosysMessageType,
        nonce: String,
        ciphertext: String
    ) {
        self.version = version
        self.msgId = msgId
        self.senderDeviceId = senderDeviceId
        self.timestampMs = timestampMs
        self.type = type
        self.nonce = nonce
        self.ciphertext = ciphertext
    }

    public static func buildCanonicalAad(
        version: Int,
        msgId: String,
        senderDeviceId: String,
        timestampMs: Int64,
        type: EcosysMessageType
    ) throws -> Data {
        try validateHeader(
            version: version,
            msgId: msgId,
            senderDeviceId: senderDeviceId,
            timestampMs: timestampMs
        )
        return Data("\(version)|\(msgId)|\(senderDeviceId)|\(timestampMs)|\(type.rawValue)".utf8)
    }

    public static func seal<T: Encodable>(
        _ payload: T,
        msgId: String,
        senderDeviceId: String,
        timestampMs: Int64,
        type: EcosysMessageType,
        sessionKey: Data,
        nonceOverride: Data? = nil
    ) throws -> EcosysEnvelope {
        let aad = try buildCanonicalAad(
            version: currentVersion,
            msgId: msgId,
            senderDeviceId: senderDeviceId,
            timestampMs: timestampMs,
            type: type
        )

        let nonceData: Data
        if let override = nonceOverride {
            guard override.count == EcosysCrypto.nonceLength else {
                throw EcosysEnvelopeError.invalidNonceLength
            }
            nonceData = override
        } else {
            nonceData = AES.GCM.Nonce().withUnsafeBytes { Data($0) }
        }

        let encoder = JSONEncoder()
        let plaintext = try encoder.encode(payload)
        let ciphertextPlusTag = try EcosysCrypto.encryptAesGcm(
            key: sessionKey,
            nonce: nonceData,
            plaintext: plaintext,
            aad: aad
        )

        return EcosysEnvelope(
            version: currentVersion,
            msgId: msgId,
            senderDeviceId: senderDeviceId,
            timestampMs: timestampMs,
            type: type,
            nonce: nonceData.base64EncodedString(),
            ciphertext: ciphertextPlusTag.base64EncodedString()
        )
    }

    public func open<T: Decodable>(_ payloadType: T.Type, sessionKey: Data) throws -> T {
        let aad = try Self.buildCanonicalAad(
            version: version,
            msgId: msgId,
            senderDeviceId: senderDeviceId,
            timestampMs: timestampMs,
            type: type
        )

        guard let nonceData = Data(base64Encoded: nonce),
              let ciphertextData = Data(base64Encoded: ciphertext) else {
            throw EcosysEnvelopeError.invalidBase64
        }

        guard nonceData.count == EcosysCrypto.nonceLength else {
            throw EcosysEnvelopeError.invalidNonceLength
        }

        let plaintext = try EcosysCrypto.decryptAesGcm(
            key: sessionKey,
            nonce: nonceData,
            ciphertextPlusTag: ciphertextData,
            aad: aad
        )
        return try JSONDecoder().decode(payloadType, from: plaintext)
    }

    public func toJsonData() throws -> Data {
        try JSONEncoder().encode(self)
    }

    public static func fromJsonData(_ data: Data) throws -> EcosysEnvelope {
        let envelope = try JSONDecoder().decode(EcosysEnvelope.self, from: data)
        try validateHeader(
            version: envelope.version,
            msgId: envelope.msgId,
            senderDeviceId: envelope.senderDeviceId,
            timestampMs: envelope.timestampMs
        )
        guard !envelope.nonce.isEmpty, !envelope.ciphertext.isEmpty else {
            throw EcosysEnvelopeError.invalidBase64
        }
        return envelope
    }

    private static func validateHeader(
        version: Int,
        msgId: String,
        senderDeviceId: String,
        timestampMs: Int64
    ) throws {
        guard version == currentVersion else {
            throw EcosysEnvelopeError.unsupportedVersion(version)
        }
        guard isLowercaseCanonicalUuid(msgId) else {
            throw EcosysEnvelopeError.invalidMsgId
        }
        guard !senderDeviceId.isEmpty,
              senderDeviceId.count <= 128,
              !senderDeviceId.contains("|"),
              !senderDeviceId.contains("\r"),
              !senderDeviceId.contains("\n") else {
            throw EcosysEnvelopeError.invalidSenderDeviceId
        }
        guard timestampMs >= 0 else {
            throw EcosysEnvelopeError.negativeTimestamp
        }
    }

    private static func isLowercaseCanonicalUuid(_ value: String) -> Bool {
        guard value.count == 36, UUID(uuidString: value) != nil else {
            return false
        }
        return value == value.lowercased()
    }
}
