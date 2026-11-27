// ClipboardSyncService.swift
// Ecosys iOS App
// Two-way clipboard sync between iPhone and Windows PC over encrypted WebSocket.

import Foundation
import UIKit
import CryptoKit
import Observation

@Observable
final class ClipboardSyncService {

    // MARK: - Dependencies (injected)

    private weak var wsClient: EcosysWebSocketClientWrapper?
    private var sharedKey: SymmetricKey?

    // MARK: - State

    private(set) var lastSyncedText: String?
    private(set) var lastSyncedAt: Date?
    private(set) var isSyncing: Bool = false

    private var sequenceCounter: Int = 0
    private let deviceId = UIDevice.current.name

    // MARK: - Init

    init(wsClient: EcosysWebSocketClientWrapper? = nil, sharedKey: SymmetricKey? = nil) {
        self.wsClient = wsClient
        self.sharedKey = sharedKey
    }

    func configure(wsClient: EcosysWebSocketClientWrapper, sharedKey: SymmetricKey) {
        self.wsClient = wsClient
        self.sharedKey = sharedKey
    }

    // MARK: - Push clipboard to PC

    func pushClipboardToPC() async {
        guard let wsClient, let sharedKey else {
            print("[ClipboardSync] Not configured — no wsClient or sharedKey.")
            return
        }

        isSyncing = true
        defer { isSyncing = false }

        sequenceCounter += 1

        // Determine content type
        let pasteboard = UIPasteboard.general

        if let text = pasteboard.string {
            await sendClipboard(
                contentType: .text,
                contentBase64: Data(text.utf8).base64EncodedString(),
                wsClient: wsClient,
                sharedKey: sharedKey
            )
        } else if let image = pasteboard.image,
                  let pngData = image.pngData() {
            await sendClipboard(
                contentType: .image,
                contentBase64: pngData.base64EncodedString(),
                wsClient: wsClient,
                sharedKey: sharedKey
            )
        } else {
            print("[ClipboardSync] Pasteboard has no supported content.")
        }
    }

    private func sendClipboard(
        contentType: ClipboardPayload.ContentType,
        contentBase64: String,
        wsClient: EcosysWebSocketClientWrapper,
        sharedKey: SymmetricKey
    ) async {
        let payload = ClipboardPayload(
            contentType: contentType,
            contentBase64: contentBase64,
            sourceDevice: deviceId,
            sequenceNumber: sequenceCounter
        )

        do {
            let payloadString = try payload.toJSONString()
            let message = EcosysMessage(
                type: .clipboardSync,
                deviceId: UIDevice.current.identifierForVendor?.uuidString,
                payload: payloadString
            )
            try await wsClient.send(message)
            lastSyncedText = contentType == .text ? (String(data: Data(base64Encoded: contentBase64) ?? Data(), encoding: .utf8)) : "[Image]"
            lastSyncedAt = Date()
        } catch {
            print("[ClipboardSync] Failed to send clipboard: \(error)")
        }
    }

    // MARK: - Receive from PC

    func receiveFromPC(_ payload: ClipboardPayload) {
        guard let contentData = Data(base64Encoded: payload.contentBase64) else {
            print("[ClipboardSync] Invalid base64 content.")
            return
        }

        DispatchQueue.main.async {
            switch payload.contentType {
            case .text:
                if let text = String(data: contentData, encoding: .utf8) {
                    UIPasteboard.general.string = text
                    self.lastSyncedText = text
                    self.lastSyncedAt = Date()
                    UINotificationFeedbackGenerator().notificationOccurred(.success)
                }
            case .image:
                if let image = UIImage(data: contentData) {
                    UIPasteboard.general.image = image
                    self.lastSyncedText = "[Image from PC]"
                    self.lastSyncedAt = Date()
                    UINotificationFeedbackGenerator().notificationOccurred(.success)
                }
            case .rtf:
                // Write RTF data directly
                UIPasteboard.general.setData(contentData, forPasteboardType: "public.rtf")
                self.lastSyncedAt = Date()
                UINotificationFeedbackGenerator().notificationOccurred(.success)
            }
        }
    }

    // MARK: - Request clipboard from PC

    func requestClipboardFromPC() async -> String? {
        guard let wsClient else { return nil }
        let message = EcosysMessage(
            type: .clipboardRequest,
            deviceId: UIDevice.current.identifierForVendor?.uuidString
        )
        do {
            try await wsClient.send(message)
            return nil  // Response arrives via onMessage callback
        } catch {
            print("[ClipboardSync] Failed to request clipboard: \(error)")
            return nil
        }
    }
}

// MARK: - EcosysWebSocketClientWrapper (MainActor-safe bridge to actor)

/// A thin @Observable wrapper around EcosysWebSocketClient that SwiftUI can observe.
@Observable
final class EcosysWebSocketClientWrapper {
    var isConnected: Bool = false

    private let client = EcosysWebSocketClient()
    var onMessage: ((EcosysMessage) -> Void)?

    func connect(host: String, port: Int, sharedKey: Data) {
        Task {
            await client.connect(host: host, port: port, sharedKey: sharedKey)
        }
        Task {
            // Poll connection state
            while true {
                try? await Task.sleep(nanoseconds: 1_000_000_000)
                let connected = await client.isConnected
                await MainActor.run { self.isConnected = connected }
            }
        }
        Task {
            await MainActor.run {
                self.client.onMessage = { [weak self] message in
                    self?.onMessage?(message)
                }
                self.client.onConnectionStateChanged = { [weak self] connected in
                    DispatchQueue.main.async { self?.isConnected = connected }
                }
            }
        }
    }

    func send(_ message: EcosysMessage) async throws {
        try await client.send(message)
    }

    func disconnect() {
        Task { await client.disconnect() }
    }
}
