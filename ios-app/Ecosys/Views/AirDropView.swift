import SwiftUI
import UniformTypeIdentifiers
import CryptoKit

struct AirDropView: View {
    @EnvironmentObject private var services: EcosysServiceLocator
    @State private var showFilePicker = false
    @State private var statusMessage: String?

    var body: some View {
        NavigationStack {
            List {
                Section {
                    Button {
                        showFilePicker = true
                    } label: {
                        Label("Send Files to Windows PC", systemImage: "arrow.up.doc.fill")
                    }
                } header: {
                    Text("True AirDrop")
                } footer: {
                    Text("Trusted zero-prompt transfer over local Wi-Fi.")
                }

                if let status = statusMessage {
                    Section("Status") {
                        Text(status)
                            .font(.subheadline)
                            .foregroundStyle(.secondary)
                    }
                }

                Section("Active & Recent Transfers") {
                    if services.airDropService.activeTransfers.isEmpty {
                        ContentUnavailableView(
                            "No Transfers Yet",
                            systemImage: "arrow.up.arrow.down.circle",
                            description: Text("Files sent from Windows Explorer or the iOS Share Sheet appear here.")
                        )
                    } else {
                        ForEach(services.airDropService.activeTransfers) { transfer in
                            VStack(alignment: .leading, spacing: 6) {
                                Text(transfer.fileName)
                                    .font(.subheadline.weight(.medium))
                                ProgressView(value: transfer.progress, total: 100)
                            }
                        }
                    }
                }
            }
            .listStyle(.insetGrouped)
            .navigationTitle("AirDrop")
            .navigationBarTitleDisplayMode(.large)
            .fileImporter(
                isPresented: $showFilePicker,
                allowedContentTypes: [.item],
                allowsMultipleSelection: true
            ) { result in
                if case .success(let urls) = result {
                    sendUrls(urls)
                }
            }
        }
    }

    private func sendUrls(_ urls: [URL]) {
        guard let paired = services.pairingManager.pairedDevice else {
            statusMessage = "Pair with a Windows PC first."
            return
        }
        let key = SymmetricKey(data: paired.sharedKeyData)
        Task {
            for url in urls {
                let accessed = url.startAccessingSecurityScopedResource()
                defer { if accessed { url.stopAccessingSecurityScopedResource() } }
                do {
                    try await services.airDropService.sendFile(url: url, to: paired.host, port: 53317, sharedKey: key)
                    statusMessage = "Sent \(url.lastPathComponent)"
                } catch {
                    statusMessage = "Failed: \(error.localizedDescription)"
                }
            }
        }
    }
}
