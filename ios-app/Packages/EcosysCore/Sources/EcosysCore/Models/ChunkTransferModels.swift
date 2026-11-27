import Foundation

public enum ChunkUploadHeaders {
    public static let device = "X-Ecosys-Device"
    public static let fileId = "X-Ecosys-File-Id"
    public static let offset = "X-Ecosys-Offset"
    public static let chunkSha256 = "X-Ecosys-Chunk-Sha256"
    public static let signature = "X-Ecosys-Signature"
}

public struct ChunkRange: Sendable, Equatable {
    public let offset: Int64
    public let length: Int

    public init(offset: Int64, length: Int) {
        self.offset = offset
        self.length = length
    }
}

public struct ChunkMetadata: Sendable, Equatable {
    public let deviceId: String
    public let transferId: String
    public let fileId: String
    public let offset: Int64
    public let length: Int
    public let chunkSha256Hex: String
    public let signatureHex: String

    public init(
        deviceId: String,
        transferId: String,
        fileId: String,
        offset: Int64,
        length: Int,
        chunkSha256Hex: String,
        signatureHex: String
    ) {
        self.deviceId = deviceId
        self.transferId = transferId
        self.fileId = fileId
        self.offset = offset
        self.length = length
        self.chunkSha256Hex = chunkSha256Hex
        self.signatureHex = signatureHex
    }
}

public struct ChunkVerificationResult: Sendable, Equatable {
    public let isValid: Bool
    public let error: String?

    public init(isValid: Bool, error: String? = nil) {
        self.isValid = isValid
        self.error = error
    }
}

public enum ChunkTransferError: Error, Sendable, Equatable {
    case negativeSize
    case invalidChunkSize
    case negativeOffset
    case emptyField
}

public enum ChunkTransferHelper {
    public static let defaultChunkSize = 1_048_576

    public static func calculateChunkRanges(
        totalSize: Int64,
        chunkSize: Int = defaultChunkSize
    ) throws -> [ChunkRange] {
        guard totalSize >= 0 else {
            throw ChunkTransferError.negativeSize
        }
        guard chunkSize > 0 else {
            throw ChunkTransferError.invalidChunkSize
        }
        if totalSize == 0 {
            return []
        }

        var ranges: [ChunkRange] = []
        var offset: Int64 = 0
        while offset < totalSize {
            let remaining = totalSize - offset
            let length = Int(min(Int64(chunkSize), remaining))
            ranges.append(ChunkRange(offset: offset, length: length))
            offset += Int64(length)
        }
        return ranges
    }

    public static func verifyChunk(
        _ chunk: Data,
        expectedSha256Hex: String,
        offset: Int64,
        totalFileSize: Int64
    ) -> ChunkVerificationResult {
        if offset < 0 {
            return ChunkVerificationResult(isValid: false, error: "Chunk offset cannot be negative.")
        }
        if totalFileSize < 0 {
            return ChunkVerificationResult(isValid: false, error: "Total file size cannot be negative.")
        }
        if offset + Int64(chunk.count) > totalFileSize {
            return ChunkVerificationResult(isValid: false, error: "Chunk range exceeds total file size.")
        }

        let trimmed = expectedSha256Hex.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if trimmed.count != 64 {
            return ChunkVerificationResult(isValid: false, error: "Expected SHA-256 hex digest must be 64 hex characters.")
        }

        let actualHex = EcosysCrypto.sha256Hex(chunk)
        guard EcosysCrypto.constantTimeEquals(Data(actualHex.utf8), Data(trimmed.utf8)) else {
            return ChunkVerificationResult(isValid: false, error: "Chunk SHA-256 digest mismatch.")
        }

        return ChunkVerificationResult(isValid: true)
    }

    public static func signChunkHeader(
        sessionKey: Data,
        transferId: String,
        deviceId: String,
        fileId: String,
        offset: Int64,
        chunkSha256Hex: String
    ) throws -> String {
        guard !transferId.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
              !deviceId.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
              !fileId.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
              !chunkSha256Hex.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            throw ChunkTransferError.emptyField
        }
        guard offset >= 0 else {
            throw ChunkTransferError.negativeOffset
        }

        let normalizedHash = chunkSha256Hex.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let canonical = Data("\(transferId)|\(deviceId)|\(fileId)|\(offset)|\(normalizedHash)".utf8)
        return try EcosysCrypto.hmacSha256Hex(key: sessionKey, data: canonical)
    }

    public static func verifyChunkSignature(
        sessionKey: Data,
        transferId: String,
        deviceId: String,
        fileId: String,
        offset: Int64,
        chunkSha256Hex: String,
        signatureHex: String
    ) -> Bool {
        let trimmedSig = signatureHex.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard trimmedSig.count == 64 else {
            return false
        }

        guard let expected = try? signChunkHeader(
            sessionKey: sessionKey,
            transferId: transferId,
            deviceId: deviceId,
            fileId: fileId,
            offset: offset,
            chunkSha256Hex: chunkSha256Hex
        ) else {
            return false
        }

        return EcosysCrypto.constantTimeEquals(Data(expected.utf8), Data(trimmedSig.utf8))
    }
}
