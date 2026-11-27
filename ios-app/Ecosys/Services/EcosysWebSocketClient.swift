// EcosysWebSocketClient.swift
// Ecosys iOS App
// Encrypted WebSocket client with auto-reconnect and AES-256-GCM message framing.

import Foundation
import CryptoKit
import Observation

// MARK: - Actor

actor EcosysWebSocketClient {

    // MARK: - Published state (nonisolated for SwiftUI)
    // We bridge to @Observable through EcosysServiceLocator which wraps this actor.

    private(set) var isConnected: Bool = false

    // MARK: - Callbacks (set before connect)
    nonisolated var onMessage: ((EcosysMessage) -> Void)?
    nonisolated var onConnectionStateChanged: ((Bool) -> Void)?

    // MARK: - Private

    private var webSocketTask: URLSessionWebSocketTask?
    private var urlSession: URLSession?
    private var sharedKey: SymmetricKey?

    private var host: String = ""
    private var port: Int = 0
    private var reconnectAttempts: Int = 0
    private var shouldReconnect: Bool = false
    private var reconnectTask: Task<Void, Never>?

    private let deviceId: String = UIDevice.current.identifierForVendor?.uuidString ?? UUID().uuidString

    private static let maxReconnectAttempts = 10
    private static let baseReconnectDelay: TimeInterval = 1.0
    private static let maxReconnectDelay: TimeInterval = 30.0

    // MARK: - Connect

    func connect(host: String, port: Int, sharedKey: Data) {
        self.host = host
        self.port = port
        self.sharedKey = SymmetricKey(data: sharedKey)
        self.shouldReconnect = true
        self.reconnectAttempts = 0
        performConnect()
    }

    private func performConnect() {
        guard shouldReconnect else { return }
        guard let sharedKey else { return }

        let urlString = "ws://\(host):\(port)/ecosys/ws"
        guard let url = URL(string: urlString) else {
            print("[WebSocket] Invalid URL: \(urlString)")
            return
        }

        // Create a URLSession with a delegate for SSL/TLS (plain ws:// for LAN)
        let config = URLSessionConfiguration.default
        config.waitsForConnectivity = false
        config.timeoutIntervalForRequest = 10
        let session = URLSession(configuration: config)
        self.urlSession = session

        var request = URLRequest(url: url)
        request.timeoutInterval = 10

        let task = session.webSocketTask(with: request)
        self.webSocketTask = task
        task.resume()

        // Start receive loop
        Task { [weak self] in
            await self?.receiveLoop(task: task, sharedKey: sharedKey)
        }

        // Send ping to verify connection
        Task { [weak self] in
            try? await Task.sleep(nanoseconds: 500_000_000)
            await self?.sendPing()
        }
    }

    // MARK: - Receive loop

    private func receiveLoop(task: URLSessionWebSocketTask, sharedKey: SymmetricKey) async {
        // Mark connected
        setConnected(true)

        while task.state == .running || task.state == .suspended {
            do {
                let message = try await task.receive()
                switch message {
                case .data(let data):
                    await handleIncomingData(data, sharedKey: sharedKey)
                case .string(let string):
                    if let data = string.data(using: .utf8) {
                        await handleIncomingData(data, sharedKey: sharedKey)
                    }
                @unknown default:
                    break
                }
            } catch {
                print("[WebSocket] Receive error: \(error)")
                break
            }
        }

        // Connection lost
        setConnected(false)
        scheduleReconnect()
    }

    private func handleIncomingData(_ data: Data, sharedKey: SymmetricKey) async {
        // Data is: 4-byte big-endian length prefix + encrypted payload
        // OR plain JSON (for unencrypted ping/pong during handshake)
        do {
            // Attempt to decrypt first
            let decrypted: Data
            if data.count > 4 {
                let lengthPrefix = data.prefix(4)
                let payloadLength = lengthPrefix.withUnsafeBytes { $0.load(as: UInt32.self).bigEndian }
                if Int(payloadLength) == data.count - 4 {
                    let encryptedPayload = data.suffix(from: 4)
                    decrypted = try CryptoEngine.decrypt(data: Data(encryptedPayload), using: sharedKey)
                } else {
                    decrypted = data
                }
            } else {
                decrypted = data
            }

            let decoder = JSONDecoder()
            decoder.dateDecodingStrategy = .iso8601
            let ecosysMessage = try decoder.decode(EcosysMessage.self, from: decrypted)
            onMessage?(ecosysMessage)
        } catch {
            print("[WebSocket] Failed to decode message: \(error)")
        }
    }

    // MARK: - Send

    func send(_ message: EcosysMessage) async throws {
        guard let task = webSocketTask, task.state == .running else {
            throw WebSocketError.notConnected
        }
        guard let key = sharedKey else {
            throw WebSocketError.noSharedKey
        }

        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        let jsonData = try encoder.encode(message)

        // Encrypt
        let encrypted = try CryptoEngine.encrypt(data: jsonData, using: key)

        // Prepend 4-byte big-endian length
        var length = UInt32(encrypted.count).bigEndian
        var frame = Data(bytes: &length, count: 4)
        frame.append(encrypted)

        try await task.send(.data(frame))
    }

    // MARK: - Ping

    private func sendPing() async {
        webSocketTask?.sendPing { [weak self] error in
            if let error {
                print("[WebSocket] Ping failed: \(error)")
                Task { [weak self] in
                    await self?.disconnect()
                    await self?.scheduleReconnect()
                }
            } else {
                Task { [weak self] in
                    await self?.setConnected(true)
                }
            }
        }
    }

    // MARK: - Disconnect / Reconnect

    func disconnect() {
        shouldReconnect = false
        reconnectTask?.cancel()
        webSocketTask?.cancel(with: .goingAway, reason: nil)
        webSocketTask = nil
        urlSession?.invalidateAndCancel()
        urlSession = nil
        setConnected(false)
    }

    private func scheduleReconnect() {
        guard shouldReconnect, reconnectAttempts < Self.maxReconnectAttempts else {
            print("[WebSocket] Max reconnect attempts reached or reconnect disabled.")
            return
        }

        reconnectAttempts += 1
        let delay = min(
            Self.baseReconnectDelay * pow(2.0, Double(reconnectAttempts - 1)),
            Self.maxReconnectDelay
        )
        print("[WebSocket] Reconnecting in \(delay)s (attempt \(reconnectAttempts))...")

        reconnectTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: UInt64(delay * 1_000_000_000))
            await self?.performConnect()
        }
    }

    private func setConnected(_ value: Bool) {
        isConnected = value
        onConnectionStateChanged?(value)
    }
}

// MARK: - Errors

enum WebSocketError: LocalizedError {
    case notConnected
    case noSharedKey
    case sendFailed(String)

    var errorDescription: String? {
        switch self {
        case .notConnected:         return "WebSocket is not connected."
        case .noSharedKey:          return "No shared encryption key available."
        case .sendFailed(let r):    return "WebSocket send failed: \(r)"
        }
    }
}
