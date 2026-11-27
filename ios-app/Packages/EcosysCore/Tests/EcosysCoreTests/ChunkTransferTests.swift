import Foundation
import XCTest
@testable import EcosysCore

final class ChunkTransferTests: XCTestCase {
    func testCalculateChunkRanges() throws {
        XCTAssertEqual(try ChunkTransferHelper.calculateChunkRanges(totalSize: 0, chunkSize: 1024), [])
        XCTAssertEqual(try ChunkTransferHelper.calculateChunkRanges(totalSize: 1, chunkSize: 1024), [ChunkRange(offset: 0, length: 1)])
        XCTAssertEqual(try ChunkTransferHelper.calculateChunkRanges(totalSize: 2500, chunkSize: 1024).last, ChunkRange(offset: 2048, length: 452))
    }

    func testVerifyChunkAndSignature() throws {
        let chunk = Data([1, 2, 3, 4, 5])
        let sha = EcosysCrypto.sha256Hex(chunk)
        XCTAssertTrue(ChunkTransferHelper.verifyChunk(chunk, expectedSha256Hex: sha, offset: 0, totalFileSize: 10).isValid)
        XCTAssertFalse(ChunkTransferHelper.verifyChunk(Data([1, 2, 99, 4, 5]), expectedSha256Hex: sha, offset: 0, totalFileSize: 10).isValid)

        let sessionKey = Data(repeating: 0xAB, count: 32)
        let sig = try ChunkTransferHelper.signChunkHeader(
            sessionKey: sessionKey,
            transferId: "tx-1",
            deviceId: "dev-1",
            fileId: "file-1",
            offset: 0,
            chunkSha256Hex: sha
        )
        XCTAssertTrue(ChunkTransferHelper.verifyChunkSignature(sessionKey: sessionKey, transferId: "tx-1", deviceId: "dev-1", fileId: "file-1", offset: 0, chunkSha256Hex: sha, signatureHex: sig))
        XCTAssertFalse(ChunkTransferHelper.verifyChunkSignature(sessionKey: sessionKey, transferId: "tx-2", deviceId: "dev-1", fileId: "file-1", offset: 0, chunkSha256Hex: sha, signatureHex: sig))
    }
}
