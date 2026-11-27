import Foundation

public struct PairHelloPayload: Codable, Sendable, Equatable {
    public let deviceId: String
    public let deviceName: String
    public let platform: String
    public let publicKeyB64: String
    public let pairingCode: String
    public let protocolVersion: Int

    public init(
        deviceId: String,
        deviceName: String,
        platform: String,
        publicKeyB64: String,
        pairingCode: String,
        protocolVersion: Int = 1
    ) {
        self.deviceId = deviceId
        self.deviceName = deviceName
        self.platform = platform
        self.publicKeyB64 = publicKeyB64
        self.pairingCode = pairingCode
        self.protocolVersion = protocolVersion
    }
}

public struct PairConfirmPayload: Codable, Sendable, Equatable {
    public let deviceId: String
    public let deviceName: String
    public let platform: String
    public let publicKeyB64: String
    public let accepted: Bool
    public let reason: String?

    public init(
        deviceId: String,
        deviceName: String,
        platform: String,
        publicKeyB64: String,
        accepted: Bool,
        reason: String? = nil
    ) {
        self.deviceId = deviceId
        self.deviceName = deviceName
        self.platform = platform
        self.publicKeyB64 = publicKeyB64
        self.accepted = accepted
        self.reason = reason
    }
}

public struct PingPayload: Codable, Sendable, Equatable {
    public let seq: Int64
    public let sentAtMs: Int64
    public let echo: String?

    public init(seq: Int64, sentAtMs: Int64, echo: String? = nil) {
        self.seq = seq
        self.sentAtMs = sentAtMs
        self.echo = echo
    }
}

public struct StatusUpdatePayload: Codable, Sendable, Equatable {
    public let batteryPercent: Int?
    public let isCharging: Bool?
    public let activeFocusMode: String?
    public let isMirroringActive: Bool?
    public let appVersion: String?

    public init(
        batteryPercent: Int? = nil,
        isCharging: Bool? = nil,
        activeFocusMode: String? = nil,
        isMirroringActive: Bool? = nil,
        appVersion: String? = nil
    ) {
        self.batteryPercent = batteryPercent
        self.isCharging = isCharging
        self.activeFocusMode = activeFocusMode
        self.isMirroringActive = isMirroringActive
        self.appVersion = appVersion
    }
}

public struct TransferFileDescriptor: Codable, Sendable, Equatable {
    public let id: String
    public let name: String
    public let mimeType: String
    public let sizeBytes: Int64
    public let sha256: String

    public init(id: String, name: String, mimeType: String, sizeBytes: Int64, sha256: String) {
        self.id = id
        self.name = name
        self.mimeType = mimeType
        self.sizeBytes = sizeBytes
        self.sha256 = sha256
    }
}

public struct AirDropOfferPayload: Codable, Sendable, Equatable {
    public let transferId: String
    public let autoAccept: Bool
    public let totalBytes: Int64
    public let files: [TransferFileDescriptor]

    public init(transferId: String, autoAccept: Bool, totalBytes: Int64, files: [TransferFileDescriptor]) {
        self.transferId = transferId
        self.autoAccept = autoAccept
        self.totalBytes = totalBytes
        self.files = files
    }
}

public struct AirDropAckPayload: Codable, Sendable, Equatable {
    public let transferId: String
    public let accepted: Bool
    public let rejectedReason: String?
    public let resumeOffsets: [String: Int64]?

    public init(
        transferId: String,
        accepted: Bool,
        rejectedReason: String? = nil,
        resumeOffsets: [String: Int64]? = nil
    ) {
        self.transferId = transferId
        self.accepted = accepted
        self.rejectedReason = rejectedReason
        self.resumeOffsets = resumeOffsets
    }
}

public struct AirDropCancelPayload: Codable, Sendable, Equatable {
    public let transferId: String
    public let reason: String?

    public init(transferId: String, reason: String? = nil) {
        self.transferId = transferId
        self.reason = reason
    }
}

public struct HandoffOpenPayload: Codable, Sendable, Equatable {
    public let kind: String
    public let value: String
    public let title: String?

    public init(kind: String, value: String, title: String? = nil) {
        self.kind = kind
        self.value = value
        self.title = title
    }
}

public struct ClipboardSyncPayload: Codable, Sendable, Equatable {
    public let changeId: String
    public let contentType: String
    public let text: String?
    public let dataB64: String?
    public let originDeviceId: String
    public let createdAtMs: Int64

    public init(
        changeId: String,
        contentType: String,
        text: String? = nil,
        dataB64: String? = nil,
        originDeviceId: String,
        createdAtMs: Int64
    ) {
        self.changeId = changeId
        self.contentType = contentType
        self.text = text
        self.dataB64 = dataB64
        self.originDeviceId = originDeviceId
        self.createdAtMs = createdAtMs
    }
}

public struct FocusSyncPayload: Codable, Sendable, Equatable {
    public let enabled: Bool
    public let modeName: String
    public let source: String
    public let updatedAtMs: Int64

    public init(enabled: Bool, modeName: String, source: String, updatedAtMs: Int64) {
        self.enabled = enabled
        self.modeName = modeName
        self.source = source
        self.updatedAtMs = updatedAtMs
    }
}

public struct ScanRequestPayload: Codable, Sendable, Equatable {
    public let requestId: String
    public let targetFolder: String?
    public let copyToClipboard: Bool
    public let outputFormat: String

    public init(requestId: String, targetFolder: String? = nil, copyToClipboard: Bool, outputFormat: String) {
        self.requestId = requestId
        self.targetFolder = targetFolder
        self.copyToClipboard = copyToClipboard
        self.outputFormat = outputFormat
    }
}

public struct ScanResultPayload: Codable, Sendable, Equatable {
    public let requestId: String
    public let success: Bool
    public let mimeType: String?
    public let transferId: String?
    public let inlineDataB64: String?
    public let error: String?

    public init(
        requestId: String,
        success: Bool,
        mimeType: String? = nil,
        transferId: String? = nil,
        inlineDataB64: String? = nil,
        error: String? = nil
    ) {
        self.requestId = requestId
        self.success = success
        self.mimeType = mimeType
        self.transferId = transferId
        self.inlineDataB64 = inlineDataB64
        self.error = error
    }
}

public struct SketchRequestPayload: Codable, Sendable, Equatable {
    public let requestId: String
    public let transparentBackground: Bool
    public let outputFormat: String

    public init(requestId: String, transparentBackground: Bool, outputFormat: String) {
        self.requestId = requestId
        self.transparentBackground = transparentBackground
        self.outputFormat = outputFormat
    }
}

public struct SketchResultPayload: Codable, Sendable, Equatable {
    public let requestId: String
    public let success: Bool
    public let mimeType: String?
    public let transferId: String?
    public let inlineDataB64: String?
    public let error: String?

    public init(
        requestId: String,
        success: Bool,
        mimeType: String? = nil,
        transferId: String? = nil,
        inlineDataB64: String? = nil,
        error: String? = nil
    ) {
        self.requestId = requestId
        self.success = success
        self.mimeType = mimeType
        self.transferId = transferId
        self.inlineDataB64 = inlineDataB64
        self.error = error
    }
}
