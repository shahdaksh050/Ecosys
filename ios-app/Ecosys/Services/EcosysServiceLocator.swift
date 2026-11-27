import Foundation
import SwiftUI
import CryptoKit
import UIKit
import EcosysCore

@MainActor
final class EcosysServiceLocator: ObservableObject {
    static let shared = EcosysServiceLocator()

    let pairingManager = PairingManager()
    let mdnsDiscovery = MdnsDiscovery()
    let webSocketClient = EcosysWebSocketClient()
    let airDropService = AirDropService()
    let clipboardSync = ClipboardSyncService()

    @Published var isConnected = false
    @Published var focusSyncEnabled = true

    private init() {
        mdnsDiscovery.startBrowsing()
        mdnsDiscovery.onPeerFound = { [weak self] _, host, port in
            Task { @MainActor in
                guard let self, let paired = self.pairingManager.pairedDevice else { return }
                await self.webSocketClient.connect(host: host, port: port, sharedKey: paired.sharedKeyData)
                self.isConnected = true
            }
        }
    }

    func startServices() {
        mdnsDiscovery.startBrowsing()
        mdnsDiscovery.startAdvertising(deviceName: UIDevice.current.name, port: 53317)
        if let paired = pairingManager.pairedDevice {
            let key = SymmetricKey(data: paired.sharedKeyData)
            airDropService.startReceivingServer(port: 53317, sharedKey: key) { _ in }
            Task {
                await webSocketClient.connect(host: paired.host, port: paired.port, sharedKey: paired.sharedKeyData)
                isConnected = true
            }
        }
    }

    func handleIncomingEnvelope(_ envelope: EcosysCore.EcosysEnvelope, key: SymmetricKey) {
        switch envelope.type {
        case EcosysMessageType.clipboardSync.rawValue:
            if let payload = try? envelope.open(ClipboardSyncPayload.self, using: key),
               let text = payload.text, !text.isEmpty {
                UIPasteboard.general.string = text
            }
        case EcosysMessageType.handoffOpen.rawValue:
            if let payload = try? envelope.open(HandoffOpenPayload.self, using: key),
               let url = URL(string: payload.value) {
                UIApplication.shared.open(url)
            }
        case EcosysMessageType.focusSync.rawValue:
            if let payload = try? envelope.open(FocusSyncPayload.self, using: key) {
                focusSyncEnabled = payload.enabled
            }
        default:
            break
        }
    }
}
