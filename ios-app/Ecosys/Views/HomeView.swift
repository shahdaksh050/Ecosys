import SwiftUI
import AVKit
import CoreImage.CIFilterBuiltins
import EcosysCore

struct HomeView: View {
    @EnvironmentObject private var services: EcosysServiceLocator
    @State private var showScanner = false
    @State private var showSketch = false
    @State private var clipboardToast: String?

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(spacing: 20) {
                    if let paired = services.pairingManager.pairedDevice {
                        connectedCard(deviceName: paired.deviceName)
                        quickActionsGrid
                    } else {
                        pairingQrCard
                    }
                }
                .padding(.horizontal, 16)
                .padding(.vertical, 20)
            }
            .background(Color(.systemGroupedBackground).ignoresSafeArea())
            .navigationTitle("Ecosys")
            .navigationBarTitleDisplayMode(.large)
            .sheet(isPresented: $showScanner) {
                VisionKitScannerView { _ in showScanner = false }
            }
            .sheet(isPresented: $showSketch) {
                PencilKitSketchView { _ in showSketch = false }
            }
            .overlay(alignment: .bottom) {
                if let toast = clipboardToast {
                    Text(toast)
                        .font(.footnote.weight(.medium))
                        .padding(.horizontal, 16)
                        .padding(.vertical, 10)
                        .background(.ultraThinMaterial, in: Capsule())
                        .padding(.bottom, 16)
                        .transition(.move(edge: .bottom).combined(with: .opacity))
                }
            }
        }
    }

    private func connectedCard(deviceName: String) -> some View {
        HStack(spacing: 14) {
            Image(systemName: "pc")
                .font(.title2.weight(.semibold))
                .foregroundStyle(.tint)
                .frame(width: 44, height: 44)
                .background(.tint.opacity(0.12), in: RoundedRectangle(cornerRadius: 12, style: .continuous))

            VStack(alignment: .leading, spacing: 3) {
                Text(deviceName)
                    .font(.headline)
                HStack(spacing: 6) {
                    Circle()
                        .fill(services.isConnected ? Color.green : Color.orange)
                        .frame(width: 8, height: 8)
                    Text(services.isConnected ? "Connected on LAN" : "Searching on local network…")
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                }
            }
            Spacer()
        }
        .padding(16)
        .background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: 18, style: .continuous))
    }

    private var pairingQrCard: some View {
        VStack(spacing: 16) {
            let payload = services.pairingManager.generateQrPayload()
            if let qr = generateQRCode(from: payload) {
                Image(uiImage: qr)
                    .interpolation(.none)
                    .resizable()
                    .scaledToFit()
                    .frame(width: 190, height: 190)
                    .padding(12)
                    .background(Color.white, in: RoundedRectangle(cornerRadius: 16, style: .continuous))
            }
            Text("Pair with Windows PC")
                .font(.title3.weight(.semibold))
            Text("Open Ecosys on your Windows 11 PC or scan from your PC's QR code to establish an encrypted link.")
                .font(.subheadline)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
        }
        .padding(24)
        .frame(maxWidth: .infinity)
        .background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: 20, style: .continuous))
    }

    private var quickActionsGrid: some View {
        LazyVGrid(columns: [GridItem(.flexible(), spacing: 12), GridItem(.flexible(), spacing: 12)], spacing: 12) {
            actionCard(icon: "doc.on.clipboard.fill", title: "Copy Clipboard", subtitle: "Push to PC") {
                services.clipboardSync.pushClipboardToPC()
                withAnimation(.spring(response: 0.35, dampingFraction: 0.75)) {
                    clipboardToast = "Clipboard pushed to PC"
                }
                DispatchQueue.main.asyncAfter(deadline: .now() + 2) {
                    withAnimation { clipboardToast = nil }
                }
            }

            actionCard(icon: "doc.viewfinder.fill", title: "Scan Document", subtitle: "Send PDF to PC") {
                showScanner = true
            }

            actionCard(icon: "pencil.tip.crop.circle.fill", title: "Sketch Pad", subtitle: "Draw to PC") {
                showSketch = true
            }

            airPlayMirrorCard
        }
    }

    private func actionCard(icon: String, title: String, subtitle: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            VStack(alignment: .leading, spacing: 8) {
                Image(systemName: icon)
                    .font(.title2)
                    .foregroundStyle(.tint)
                Text(title)
                    .font(.subheadline.weight(.semibold))
                    .foregroundStyle(.primary)
                Text(subtitle)
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(16)
            .background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: 16, style: .continuous))
        }
        .buttonStyle(.plain)
    }

    private var airPlayMirrorCard: some View {
        VStack(alignment: .leading, spacing: 8) {
            AirPlayRoutePicker()
                .frame(width: 28, height: 28)
            Text("Mirror Screen")
                .font(.subheadline.weight(.semibold))
            Text("AirPlay to PC")
                .font(.caption)
                .foregroundStyle(.secondary)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(16)
        .background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: 16, style: .continuous))
    }

    private func generateQRCode(from string: String) -> UIImage? {
        let context = CIContext()
        let filter = CIFilter.qrCodeGenerator()
        filter.message = Data(string.utf8)
        guard let output = filter.outputImage,
              let cgImage = context.createCGImage(output, from: output.extent) else { return nil }
        return UIImage(cgImage: cgImage)
    }
}

private struct AirPlayRoutePicker: UIViewRepresentable {
    func makeUIView(context: Context) -> AVRoutePickerView {
        let picker = AVRoutePickerView()
        picker.tintColor = .systemBlue
        picker.prioritizesVideoDevices = true
        return picker
    }
    func updateUIView(_ uiView: AVRoutePickerView, context: Context) {}
}
