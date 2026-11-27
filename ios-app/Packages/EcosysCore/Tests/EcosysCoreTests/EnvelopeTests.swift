import Foundation
import XCTest
@testable import EcosysCore

final class EnvelopeTests: XCTestCase {
    private func makeSessionKey() throws -> Data {
        let a = EcosysCrypto.generateX25519KeyPair()
        let b = EcosysCrypto.generateX25519KeyPair()
        let secret = try EcosysCrypto.computeX25519SharedSecret(privateKey: a.privateKey, peerPublicKey: b.publicKey)
        return try EcosysCrypto.deriveSessionKey(
            sharedSecret: secret,
            deviceIdA: "11111111-1111-4111-8111-111111111111",
            deviceIdB: "22222222-2222-4222-8222-222222222222"
        )
    }

    func testAllFourteenMessageTypesRoundTrip() throws {
        let key = try makeSessionKey()
        let sender = "11111111-1111-4111-8111-111111111111"
        let ts: Int64 = 1764180000000

        try assertRoundTrip(PairHelloPayload(deviceId: sender, deviceName: "iPhone", platform: "iOS", publicKeyB64: "hSDwCYkwp1R0i33ctD73Wg2/Og0mOBr066SpjqqbTmo=", pairingCode: "004812"), type: .pairHello, key: key, sender: sender, ts: ts)
        try assertRoundTrip(PairConfirmPayload(deviceId: sender, deviceName: "PC", platform: "Windows", publicKeyB64: "3p7bfXt9wbTTW2HC7OQ1Nz+DQ8hbeGdNrfx+FG+IK08=", accepted: true), type: .pairConfirm, key: key, sender: sender, ts: ts)
        try assertRoundTrip(PingPayload(seq: 7, sentAtMs: ts, echo: "hello"), type: .ping, key: key, sender: sender, ts: ts)
        try assertRoundTrip(StatusUpdatePayload(batteryPercent: 95, isCharging: true, activeFocusMode: "Work", isMirroringActive: false, appVersion: "1.0.0"), type: .statusUpdate, key: key, sender: sender, ts: ts)
        try assertRoundTrip(AirDropOfferPayload(transferId: "tx-1", autoAccept: true, totalBytes: 2048, files: [TransferFileDescriptor(id: "f1", name: "pic.jpg", mimeType: "image/jpeg", sizeBytes: 2048, sha256: String(repeating: "a", count: 64))]), type: .airdropOffer, key: key, sender: sender, ts: ts)
        try assertRoundTrip(AirDropAckPayload(transferId: "tx-1", accepted: true, rejectedReason: nil, resumeOffsets: ["f1": 0]), type: .airdropAck, key: key, sender: sender, ts: ts)
        try assertRoundTrip(AirDropCancelPayload(transferId: "tx-1", reason: "cancelled"), type: .airdropCancel, key: key, sender: sender, ts: ts)
        try assertRoundTrip(HandoffOpenPayload(kind: "url", value: "https://apple.com", title: "Apple"), type: .handoffOpen, key: key, sender: sender, ts: ts)
        try assertRoundTrip(ClipboardSyncPayload(changeId: "chg-1", contentType: "text/plain", text: "hi", dataB64: nil, originDeviceId: sender, createdAtMs: ts), type: .clipboardSync, key: key, sender: sender, ts: ts)
        try assertRoundTrip(FocusSyncPayload(enabled: true, modeName: "Work", source: "iOS", updatedAtMs: ts), type: .focusSync, key: key, sender: sender, ts: ts)
        try assertRoundTrip(ScanRequestPayload(requestId: "s-1", targetFolder: "Scans", copyToClipboard: true, outputFormat: "pdf"), type: .scanRequest, key: key, sender: sender, ts: ts)
        try assertRoundTrip(ScanResultPayload(requestId: "s-1", success: true, mimeType: "application/pdf", transferId: "tx-s-1"), type: .scanResult, key: key, sender: sender, ts: ts)
        try assertRoundTrip(SketchRequestPayload(requestId: "k-1", transparentBackground: true, outputFormat: "png"), type: .sketchRequest, key: key, sender: sender, ts: ts)
        try assertRoundTrip(SketchResultPayload(requestId: "k-1", success: false, error: "cancelled"), type: .sketchResult, key: key, sender: sender, ts: ts)
    }

    func testRejectsPipeInSenderAndTamperedAad() throws {
        let key = try makeSessionKey()
        let msgId = "550e8400-e29b-41d4-a716-446655440000"

        XCTAssertThrowsError(try EcosysEnvelope.seal(PingPayload(seq: 1, sentAtMs: 0), msgId: msgId, senderDeviceId: "bad|id", timestampMs: 0, type: .ping, sessionKey: key))
        XCTAssertThrowsError(try EcosysEnvelope.seal(PingPayload(seq: 1, sentAtMs: 0), msgId: msgId.uppercased(), senderDeviceId: "dev-1", timestampMs: 0, type: .ping, sessionKey: key))

        let sealed = try EcosysEnvelope.seal(PingPayload(seq: 1, sentAtMs: 100), msgId: msgId, senderDeviceId: "dev-1", timestampMs: 100, type: .ping, sessionKey: key)
        let tampered = EcosysEnvelope(version: sealed.version, msgId: sealed.msgId, senderDeviceId: sealed.senderDeviceId, timestampMs: 101, type: sealed.type, nonce: sealed.nonce, ciphertext: sealed.ciphertext)
        XCTAssertThrowsError(try tampered.open(PingPayload.self, sessionKey: key))
    }

    private func assertRoundTrip<T: Codable & Equatable>(
        _ payload: T,
        type: EcosysMessageType,
        key: Data,
        sender: String,
        ts: Int64
    ) throws {
        let msgId = UUID().uuidString.lowercased()
        let envelope = try EcosysEnvelope.seal(payload, msgId: msgId, senderDeviceId: sender, timestampMs: ts, type: type, sessionKey: key)
        let data = try envelope.toJsonData()
        let decoded = try EcosysEnvelope.fromJsonData(data)
        let opened = try decoded.open(T.self, sessionKey: key)
        XCTAssertEqual(opened, payload)
    }
}
