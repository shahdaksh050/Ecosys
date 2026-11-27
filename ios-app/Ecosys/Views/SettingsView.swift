import SwiftUI

struct SettingsView: View {
    @EnvironmentObject private var services: EcosysServiceLocator

    var body: some View {
        NavigationStack {
            List {
                Section("Device") {
                    LabeledContent("iPhone", value: UIDevice.current.name)
                    if let paired = services.pairingManager.pairedDevice {
                        LabeledContent("Paired PC", value: paired.deviceName)
                        LabeledContent("Status", value: services.isConnected ? "Connected" : "Standby")
                    } else {
                        LabeledContent("Status", value: "Not Paired")
                    }
                }

                if services.pairingManager.pairedDevice != nil {
                    Section("Pairing") {
                        Button("Revoke Pairing", role: .destructive) {
                            services.pairingManager.revokePairing()
                        }
                    }
                }

                Section {
                    LabeledContent("Action Button", value: "Push Clipboard to PC")
                    Toggle("Sync Focus Mode with PC", isOn: $services.focusSyncEnabled)
                } header: {
                    Text("Shortcuts & Focus Sync")
                } footer: {
                    Text("Bind 'Push Clipboard to PC' to your Action Button or Back Tap, and add a Focus Automation in Apple Shortcuts using 'Sync Focus Mode to PC'.")
                }

                Section("About") {
                    LabeledContent("Version", value: "1.0.0")
                    LabeledContent("Protocol", value: "X25519 + AES-256-GCM")
                }
            }
            .listStyle(.insetGrouped)
            .navigationTitle("Settings")
            .navigationBarTitleDisplayMode(.large)
        }
    }
}
