// AirDropService.swift
// Ecosys iOS App
// File transfer service: chunked upload to Windows server + NWListener receiver.

import Foundation
import Network
import CryptoKit
import Observation
import UniformTypeIdentifiers

// MARK: - Transfer models

enum TransferDirection {
    case sending
    case receiving
}

struct FileTransfer: Identifiable {
    let id: UUID
    let fileName: String
    var progress: Double
    let direction: TransferDirection
    var localURL: URL?
    var errorMessage: String?
}

// MARK: - AirDropService

@Observable
final class AirDropService {

    var activeTransfers: [FileTransfer] = []
    var receivedFiles: [ReceivedFile] = []

    private let chunkSize: Int = 256 * 1024  // 256 KB
    private var listener: NWListener?
    private let listenerQueue = DispatchQueue(label: "com.ecosys.airdrop.listener", qos: .utility)

    struct ReceivedFile: Identifiable {
        let id = UUID()
        let fileName: String
        let localURL: URL
        let receivedAt: Date
        var fileSize: Int64
    }

    // MARK: - Send file

    func sendFile(
        url: URL,
        to host: String,
        port: Int,
        sharedKey: SymmetricKey
    ) async throws {
        let fileName = url.lastPathComponent
        let transferId = UUID().uuidString

        // Create transfer entry
        let transfer = FileTransfer(
            id: UUID(),
            fileName: fileName,
            progress: 0.0,
            direction: .sending
        )
        addTransfer(transfer)

        guard url.startAccessingSecurityScopedResource() else {
            throw AirDropError.fileAccess
        }
        defer { url.stopAccessingSecurityScopedResource() }

        let fileData = try Data(contentsOf: url)
        let totalBytes = fileData.count
        let chunks = stride(from: 0, to: totalBytes, by: chunkSize).map { start -> Data in
            let end = min(start + chunkSize, totalBytes)
            return fileData[start..<end]
        }
        let totalChunks = chunks.count

        // Determine MIME type
        let mimeType = UTType(filenameExtension: url.pathExtension)?.preferredMIMEType ?? "application/octet-stream"
        let checksum = CryptoEngine.sha256(data: fileData)

        // POST /transfer/init
        let initPayload = FileTransferRequestPayload(
            transferId: transferId,
            fileName: fileName,
            fileSizeBytes: Int64(totalBytes),
            totalChunks: totalChunks,
            chunkSizeBytes: chunkSize,
            mimeType: mimeType,
            checksum: checksum
        )

        let baseURL = "http://\(host):\(port)/ecosys/airdrop"
        try await postJSON(initPayload, to: "\(baseURL)/init", sharedKey: sharedKey)

        // POST each chunk
        for (index, chunk) in chunks.enumerated() {
            let chunkChecksum = CryptoEngine.sha256(data: chunk)
            let encryptedChunk = try CryptoEngine.encrypt(data: chunk, using: sharedKey)
            let chunkPayload = FileChunkPayload(
                transferId: transferId,
                chunkIndex: index,
                totalChunks: totalChunks,
                dataBase64: encryptedChunk.base64EncodedString(),
                chunkChecksum: chunkChecksum
            )
            try await postJSON(chunkPayload, to: "\(baseURL)/chunk", sharedKey: sharedKey)

            let progress = Double(index + 1) / Double(totalChunks)
            updateTransferProgress(id: transfer.id, progress: progress)
        }

        // POST complete
        let completePayload = FileTransferCompletePayload(
            transferId: transferId,
            success: true,
            reason: nil
        )
        try await postJSON(completePayload, to: "\(baseURL)/complete", sharedKey: sharedKey)
        removeTransfer(id: transfer.id)
    }

    // MARK: - Receive server

    func startReceivingServer(
        port: Int,
        sharedKey: SymmetricKey,
        downloadCompletion: @escaping (URL) -> Void
    ) {
        stopReceivingServer()

        let params = NWParameters.tcp
        guard let nwPort = NWEndpoint.Port(rawValue: UInt16(port)) else { return }

        do {
            let listener = try NWListener(using: params, on: nwPort)
            self.listener = listener

            // In-flight reassembly buffer
            var assemblyBuffers: [String: FileAssemblyBuffer] = [:]

            listener.newConnectionHandler = { [weak self] connection in
                connection.start(queue: self?.listenerQueue ?? .main)
                self?.handleIncomingConnection(
                    connection,
                    sharedKey: sharedKey,
                    assemblyBuffers: &assemblyBuffers,
                    downloadCompletion: downloadCompletion
                )
            }
            listener.start(queue: listenerQueue)
            print("[AirDropService] Listening for incoming files on port \(port)")
        } catch {
            print("[AirDropService] Failed to start listener: \(error)")
        }
    }

    func stopReceivingServer() {
        listener?.cancel()
        listener = nil
    }

    // MARK: - Incoming connection handler (simplified HTTP parsing)

    private func handleIncomingConnection(
        _ connection: NWConnection,
        sharedKey: SymmetricKey,
        assemblyBuffers: inout [String: FileAssemblyBuffer],
        downloadCompletion: @escaping (URL) -> Void
    ) {
        // We use a simple HTTP/1.1 request parser for the JSON chunk endpoint
        receiveHTTPRequest(connection) { [weak self] body, path in
            guard let self, let body, let path else {
                connection.cancel()
                return
            }

            let decoder = JSONDecoder()
            decoder.dateDecodingStrategy = .iso8601

            switch path {
            case "/ecosys/airdrop/init":
                if let req = try? decoder.decode(FileTransferRequestPayload.self, from: body) {
                    let buffer = FileAssemblyBuffer(request: req)
                    assemblyBuffers[req.transferId] = buffer
                    let transfer = FileTransfer(
                        id: UUID(),
                        fileName: req.fileName,
                        progress: 0.0,
                        direction: .receiving
                    )
                    self.addTransfer(transfer)
                    self.sendHTTPResponse(connection, statusCode: 200, body: "{\"ok\":true}")
                }

            case "/ecosys/airdrop/chunk":
                if let chunk = try? decoder.decode(FileChunkPayload.self, from: body),
                   var buffer = assemblyBuffers[chunk.transferId] {
                    if let encryptedData = Data(base64Encoded: chunk.dataBase64),
                       let decrypted = try? CryptoEngine.decrypt(data: encryptedData, using: sharedKey) {
                        buffer.appendChunk(index: chunk.chunkIndex, data: decrypted)
                        assemblyBuffers[chunk.transferId] = buffer
                        let progress = Double(buffer.receivedChunks) / Double(buffer.totalChunks)
                        // Update progress in active transfers
                        if let idx = self.activeTransfers.firstIndex(where: { $0.fileName == buffer.fileName }) {
                            self.activeTransfers[idx].progress = progress
                        }
                    }
                    self.sendHTTPResponse(connection, statusCode: 200, body: "{\"ok\":true}")
                }

            case "/ecosys/airdrop/complete":
                if let comp = try? decoder.decode(FileTransferCompletePayload.self, from: body),
                   let buffer = assemblyBuffers[comp.transferId],
                   comp.success {
                    if let assembled = buffer.assemble() {
                        let savedURL = self.saveToDocuments(data: assembled, fileName: buffer.fileName)
                        if let savedURL {
                            let received = ReceivedFile(
                                fileName: buffer.fileName,
                                localURL: savedURL,
                                receivedAt: Date(),
                                fileSize: Int64(assembled.count)
                            )
                            self.receivedFiles.append(received)
                            downloadCompletion(savedURL)
                        }
                    }
                    assemblyBuffers.removeValue(forKey: comp.transferId)
                    // Remove from active transfers
                    self.activeTransfers.removeAll { $0.fileName == buffer.fileName && $0.direction == .receiving }
                    self.sendHTTPResponse(connection, statusCode: 200, body: "{\"ok\":true}")
                }

            default:
                self.sendHTTPResponse(connection, statusCode: 404, body: "{\"error\":\"not found\"}")
            }
        }
    }

    // MARK: - HTTP helpers

    private func receiveHTTPRequest(_ connection: NWConnection, completion: @escaping (Data?, String?) -> Void) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 65536) { content, _, isComplete, error in
            guard let data = content, error == nil else {
                completion(nil, nil)
                return
            }
            // Parse HTTP request minimally
            if let raw = String(data: data, encoding: .utf8) {
                let lines = raw.components(separatedBy: "\r\n")
                let path = lines.first.flatMap { line -> String? in
                    let parts = line.split(separator: " ")
                    return parts.count >= 2 ? String(parts[1]) : nil
                }
                // Body follows double CRLF
                if let bodyRange = raw.range(of: "\r\n\r\n") {
                    let bodyString = String(raw[bodyRange.upperBound...])
                    let bodyData = bodyString.data(using: .utf8)
                    completion(bodyData, path)
                } else {
                    completion(nil, path)
                }
            } else {
                completion(nil, nil)
            }
        }
    }

    private func sendHTTPResponse(_ connection: NWConnection, statusCode: Int, body: String) {
        let response = "HTTP/1.1 \(statusCode) OK\r\nContent-Type: application/json\r\nContent-Length: \(body.utf8.count)\r\nConnection: close\r\n\r\n\(body)"
        connection.send(content: response.data(using: .utf8), completion: .contentProcessed { _ in
            connection.cancel()
        })
    }

    // MARK: - Helpers

    private func postJSON<T: Encodable>(_ payload: T, to urlString: String, sharedKey: SymmetricKey) async throws {
        guard let url = URL(string: urlString) else { throw AirDropError.invalidURL }
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        let jsonData = try encoder.encode(payload)
        let encrypted = try CryptoEngine.encrypt(data: jsonData, using: sharedKey)

        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.httpBody = encrypted
        request.setValue("application/octet-stream", forHTTPHeaderField: "Content-Type")
        request.timeoutInterval = 30

        let (_, response) = try await URLSession.shared.data(for: request)
        guard let http = response as? HTTPURLResponse, (200...299).contains(http.statusCode) else {
            throw AirDropError.serverError
        }
    }

    private func saveToDocuments(data: Data, fileName: String) -> URL? {
        let dir = FileManager.default.urls(for: .documentDirectory, in: .userDomainMask).first!
        let fileURL = dir.appendingPathComponent(fileName)
        do {
            try data.write(to: fileURL)
            return fileURL
        } catch {
            print("[AirDropService] Failed to save file: \(error)")
            return nil
        }
    }

    private func addTransfer(_ transfer: FileTransfer) {
        DispatchQueue.main.async { [weak self] in
            self?.activeTransfers.append(transfer)
        }
    }

    private func updateTransferProgress(id: UUID, progress: Double) {
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            if let idx = activeTransfers.firstIndex(where: { $0.id == id }) {
                activeTransfers[idx].progress = progress
            }
        }
    }

    private func removeTransfer(id: UUID) {
        DispatchQueue.main.async { [weak self] in
            self?.activeTransfers.removeAll { $0.id == id }
        }
    }

    deinit {
        stopReceivingServer()
    }
}

// MARK: - File assembly buffer

private struct FileAssemblyBuffer {
    let fileName: String
    let totalChunks: Int
    var chunks: [Int: Data] = [:]

    var receivedChunks: Int { chunks.count }

    init(request: FileTransferRequestPayload) {
        self.fileName = request.fileName
        self.totalChunks = request.totalChunks
    }

    mutating func appendChunk(index: Int, data: Data) {
        chunks[index] = data
    }

    func assemble() -> Data? {
        guard chunks.count == totalChunks else { return nil }
        var assembled = Data()
        for i in 0..<totalChunks {
            guard let chunk = chunks[i] else { return nil }
            assembled.append(chunk)
        }
        return assembled
    }
}

// MARK: - Errors

enum AirDropError: LocalizedError {
    case fileAccess
    case invalidURL
    case serverError
    case assemblyFailed

    var errorDescription: String? {
        switch self {
        case .fileAccess:       return "Cannot access security-scoped resource."
        case .invalidURL:       return "Invalid server URL."
        case .serverError:      return "Server returned an error response."
        case .assemblyFailed:   return "Failed to reassemble file chunks."
        }
    }
}
