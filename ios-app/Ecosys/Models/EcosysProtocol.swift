// EcosysProtocol.swift
// Ecosys iOS App
// Swift equivalents of the shared Ecosys protocol types.

import Foundation

// MARK: - MessageType

enum MessageType: String, Codable, CaseIterable {
    case pair                   = "Pair"
    case pairResponse           = "PairResponse"
    case clipboardSync          = "ClipboardSync"
    case clipboardRequest       = "ClipboardRequest"
    case fileTransferRequest    = "FileTransferRequest"
    case fileTransferAccepted   = "FileTransferAccepted"
    case fileTransferRejected   = "FileTransferRejected"
    case fileChunk              = "FileChunk"
    case fileTransferComplete   = "FileTransferComplete"
    case notificationMirror     = "NotificationMirror"
    case handoff                = "Handoff"
    case focusSync              = "FocusSync"
    case capture                = "Capture"
    case captureResponse        = "CaptureResponse"
    case ping                   = "Ping"
    case pong                   = "Pong"
    case disconnect             = "Disconnect"
}

// MARK: - EcosysMessage

struct EcosysMessage: Codable {
    let type: MessageType
    let deviceId: String?
    let payload: String?
    let timestamp: Date

    enum CodingKeys: String, CodingKey {
        case type
        case deviceId
        case payload
        case timestamp
    }

    init(type: MessageType, deviceId: String? = nil, payload: String? = nil, timestamp: Date = Date()) {
        self.type = type
        self.deviceId = deviceId
        self.payload = payload
        self.timestamp = timestamp
    }
}

// MARK: - PairPayload

struct PairPayload: Codable {
    /// Base64-encoded Curve25519 public key
    let publicKeyBase64: String
    let deviceName: String
    let platform: String
    let appVersion: String

    init(publicKeyBase64: String, deviceName: String, platform: String = "iOS", appVersion: String = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "1.0") {
        self.publicKeyBase64 = publicKeyBase64
        self.deviceName = deviceName
        self.platform = platform
        self.appVersion = appVersion
    }
}

// MARK: - PairResponsePayload

struct PairResponsePayload: Codable {
    let accepted: Bool
    let publicKeyBase64: String
    let deviceName: String
}

// MARK: - ClipboardPayload

struct ClipboardPayload: Codable {
    enum ContentType: String, Codable {
        case text
        case image
        case rtf
    }

    let contentType: ContentType
    /// Base64-encoded content (plain text encoded in UTF-8, or PNG bytes for images)
    let contentBase64: String
    let sourceDevice: String
    let sequenceNumber: Int
}

// MARK: - FileTransferRequestPayload

struct FileTransferRequestPayload: Codable {
    let transferId: String
    let fileName: String
    let fileSizeBytes: Int64
    let totalChunks: Int
    let chunkSizeBytes: Int
    let mimeType: String
    let checksum: String   // SHA-256 hex of whole file
}

// MARK: - FileTransferResponsePayload

struct FileTransferResponsePayload: Codable {
    let transferId: String
    let accepted: Bool
    let reason: String?
}

// MARK: - FileChunkPayload

struct FileChunkPayload: Codable {
    let transferId: String
    let chunkIndex: Int
    let totalChunks: Int
    /// Base64-encoded encrypted chunk bytes
    let dataBase64: String
    let chunkChecksum: String  // SHA-256 hex of raw chunk bytes
}

// MARK: - FileTransferCompletePayload

struct FileTransferCompletePayload: Codable {
    let transferId: String
    let success: Bool
    let reason: String?
}

// MARK: - NotificationMirrorPayload

struct NotificationMirrorPayload: Codable {
    let appName: String
    let appIdentifier: String
    let title: String
    let subtitle: String?
    let body: String
    let badgeCount: Int?
    let categoryIdentifier: String?
    let userInfo: [String: String]?
    let timestamp: Date
}

// MARK: - HandoffPayload

struct HandoffPayload: Codable {
    enum HandoffType: String, Codable {
        case url
        case text
        case document
    }

    let handoffType: HandoffType
    let contentBase64: String   // URL string, text, or base64 of file bytes
    let fileName: String?
    let mimeType: String?
    let sourceDevice: String
}

// MARK: - FocusPayload

struct FocusPayload: Codable {
    enum FocusMode: String, Codable {
        case none       = "None"
        case doNotDisturb = "DoNotDisturb"
        case sleep      = "Sleep"
        case work       = "Work"
        case personal   = "Personal"
        case driving    = "Driving"
        case custom     = "Custom"
    }

    let isActive: Bool
    let focusMode: FocusMode
    let customName: String?
    let sourceDevice: String
}

// MARK: - CapturePayload

struct CapturePayload: Codable {
    enum CaptureType: String, Codable {
        case screenshot
        case screenRecord
        case scan
        case sketch
    }

    let captureType: CaptureType
    let requestId: String
    let notes: String?
}

// MARK: - CaptureResponsePayload

struct CaptureResponsePayload: Codable {
    let requestId: String
    let success: Bool
    /// Base64-encoded image/video bytes, may be chunked separately
    let dataBase64: String?
    let mimeType: String?
    let reason: String?
}

// MARK: - JSON helpers

extension Encodable {
    /// Encodes self to a JSON string suitable for `EcosysMessage.payload`.
    func toJSONString() throws -> String {
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        let data = try encoder.encode(self)
        guard let string = String(data: data, encoding: .utf8) else {
            throw EcosysProtocolError.encodingFailed
        }
        return string
    }
}

extension String {
    /// Decodes a JSON payload string into the given Decodable type.
    func decodePayload<T: Decodable>(as type: T.Type) throws -> T {
        guard let data = self.data(using: .utf8) else {
            throw EcosysProtocolError.decodingFailed("Not valid UTF-8")
        }
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        return try decoder.decode(T.self, from: data)
    }
}

// MARK: - Protocol errors

enum EcosysProtocolError: LocalizedError {
    case encodingFailed
    case decodingFailed(String)
    case unknownMessageType(String)
    case missingPayload

    var errorDescription: String? {
        switch self {
        case .encodingFailed:               return "Failed to encode message payload."
        case .decodingFailed(let detail):   return "Failed to decode message payload: \(detail)"
        case .unknownMessageType(let t):    return "Unknown message type: \(t)"
        case .missingPayload:               return "Expected a payload but none was provided."
        }
    }
}
