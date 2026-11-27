# Ecosys — Unified macOS-Grade Continuity Suite Implementation Plan

> **Objective:** Combine the best open-source protocols and native Windows/iOS APIs into a **single unified application** (**Ecosys** for Windows 11 + **Ecosys** for iOS 18+) that matches macOS + iPhone Continuity as closely as technically possible—eliminating fragmented, "mid-tier" tools like LocalSend and Microsoft Phone Link.

---

## 1. GitHub Reference Codebases & How We Combine Them

Instead of building low-level protocols from scratch, **Ecosys** unifies proven open-source architectures into one cohesive daemon + UI:

| Capability | GitHub Reference | What We Reuse / Adapt | How We Upgrade It for macOS Parity |
|---|---|---|---|
| **Notifications & 2FA OTPs** | [`JPG-Consulting/IPhoneNotifications`](https://github.com/JPG-Consulting/IPhoneNotifications) (C#) & [`ianmarmour/ancs`](https://github.com/ianmarmour/ancs) (Rust) | WinRT BLE GATT ANCS (`7905F431-B5CE-4E99-A40F-4B1E122D00D0`) subscription & attribute parsing | Add aggressive auto-reconnect, macOS-style Windows 11 toast banners, synced `Positive`/`Negative` dismiss actions, and **automatic SMS/app 2FA OTP extraction → Windows clipboard**. |
| **iPhone Mirroring (Input)** | [`abhishek-raj/windows-ble-hid`](https://github.com/abhishek-raj/windows-ble-hid) (C++/WinRT) | Native Windows `GattServiceProvider` HID over GATT Profile (HOGP) composite Keyboard + Mouse | Scope input capture strictly to when the Ecosys Mirroring window is focused; map Windows mouse/scroll/shortcuts (`Ctrl` → `Cmd` where applicable) seamlessly. |
| **iPhone Mirroring (Video/Audio)** | [`FDH2/UxPlay`](https://github.com/FDH2/UxPlay) (C/C++ AirPlay 2) | AirPlay mirroring server (H.264/HEVC + AAC audio + FairPlay/pairing) | Embed directly inside Ecosys's WinUI 3 iPhone-framed window with D3D11/12 hardware-accelerated rendering (no external window/CLI). |
| **True AirDrop** | [`localsend/localsend`](https://github.com/localsend/localsend) (REST + TLS) & [`seemoo-lab/opendrop`](https://github.com/seemoo-lab/opendrop) | mDNS discovery + local HTTPS/TLS chunked transfer | Remove manual "Accept?" prompts for your trusted paired device; add **Windows Explorer right-click menu**, floating desktop drag-and-drop zone, and iOS **auto-save to `PHPhotoLibrary` / Files**. |
| **Universal Clipboard** | [`decentpaste/decentpaste`](https://github.com/decentpaste/decentpaste) (mDNS + AES-256-GCM) | Peer-to-peer mDNS + AES-256-GCM encrypted payload sync with PIN/QR pairing | Integrate into the same Ecosys WebSocket/QUIC channel; add iOS **Action Button / Back Tap `AppIntent`** + Share Extension + foreground sync. |
| **Full iMessage (Optional)** | [`BlueBubblesApp/bluebubbles-server`](https://github.com/BlueBubblesApp/bluebubbles-server) / OpenBubbles | Mac-hosted or Apple-ID-auth iMessage bridge | Optional plugin inside the Ecosys Messages tab if the user has/rents a Mac for initial auth or relay. |

---

## 2. Single-App Unified Architecture

```text
Ecosys (Single Windows 11 App: WinUI 3 + Background System Tray Service)
├── Core Engine (C# / .NET 8 + Native C++/WinRT Interop)
│   ├── BLE Manager: ANCS Client + HoGP HID Peripheral + HFP Call Control
│   ├── Transport: mDNS (_ecosys._tcp) + TLS 1.3 WebSocket / HTTP3 File Server
│   ├── Security: X25519 QR Pairing + AES-256-GCM Payload Encryption
│   └── Embedded UxPlay AirPlay2 Native DLL (D3D11/12 Surface)
├── OS Integrations
│   ├── Windows 11 Explorer Shell Extension ("AirDrop to iPhone")
│   ├── Global Hotkeys (Scan, Sketch, Clipboard Push, Mirror Toggle)
│   ├── Windows Toast Notification & 2FA OTP Clipboard Manager
│   └── Windows Focus / Do Not Disturb Controller
└── Unified WinUI 3 Dashboard (Mica/Acrylic macOS-inspired UI)
    ├── Home / Device Status (Battery, Connection, Quick Toggles)
    ├── iPhone Mirroring Window (Live AirPlay + Mouse/Keyboard Control)
    ├── Notifications & Calls History
    └── AirDrop Drop-Zone & Continuity Tools (Scanner, Sketch, Clipboard)

Ecosys (Single iOS 18+ App: Swift 6 + SwiftUI)
├── Main App (Pairing, AirDrop Receiver, Settings, Live Status)
├── VisionKit Document Scanner (VNDocumentCameraViewController -> PDF/PNG)
├── PencilKit Sketch Pad (PKCanvasView -> Transparent PNG/SVG)
├── Share Extension (1-Tap "AirDrop to PC" & "Handoff URL to PC")
└── AppIntents / Shortcuts Hooks (Focus Sync, Action Button Clipboard, Hotspot)
```

---

## 3. Locked-In Decisions & Phased Build Roadmap

- **iOS Build & Install:** GitHub Actions macOS CI generating unsigned/ad-hoc `.ipa` artifacts for **AltStore / Sideloadly** (no local Mac required).
- **Target Topology:** Strictly **Windows 11 + iPhone (iOS 18+)** (no Mac relay).
- **Windows Stack:** **.NET 8 WinUI 3 + C++/WinRT** single unified app + system tray daemon.

### Phase 1: Foundation, Pairing & GitHub Actions iOS CI (Week 1)
- Scaffold `windows-app/` (.NET 8 WinUI 3 + Tray service) and `ios-app/` (Swift 6 / SwiftUI + `.github/workflows/ios-ipa.yml` for AltStore/Sideloadly).
- Implement mDNS discovery (`_ecosys._tcp`), QR code X25519 key exchange, and encrypted TLS WebSocket channel.

### Phase 2: True AirDrop, Handoff, Universal Clipboard & Focus Sync (Week 2)
- **True AirDrop:** Zero-prompt trusted transfers; Windows Explorer right-click menu (*"AirDrop to iPhone"*) + floating drag-and-drop overlay; iOS 1-tap Share Extension + auto-save to `PHPhotoLibrary` / Files.
- **Universal Clipboard & Handoff:** E2EE clipboard sync + `AppIntent` for Action Button / Back Tap + 1-tap URL/Maps Handoff.
- **Focus Mode Sync:** iOS Shortcuts Focus Automation ↔ Windows 11 Focus/Do Not Disturb.

### Phase 3: BLE ANCS Notifications + 2FA OTP Auto-Copier (Week 3)
- Port/adapt `JPG-Consulting/IPhoneNotifications` into `Ecosys.BleAncs` with auto-reconnect watchdog.
- macOS-style Windows 11 toast notifications with synced **Dismiss / Quick Action** buttons.
- Deterministic 2FA OTP regex parser → auto-copy to Windows clipboard + toast confirmation.

### Phase 4: Embedded iPhone Mirroring (AirPlay + Windows BLE HID) (Week 4–5)
- Embed `FDH2/UxPlay` AirPlay 2 receiver inside a WinUI 3 `SwapChainPanel` (D3D11/12 hardware-accelerated).
- Integrate `abhishek-raj/windows-ble-hid` (`GattServiceProvider` HoGP Mouse + Keyboard) scoped to the mirroring window focus.

### Phase 5: Continuity Scanner/Sketch & Single-Installer Packaging (Week 6)
- Add `VisionKit` Document Scanner (`Ctrl+Alt+S`) & `PencilKit` Sketch Pad (`Ctrl+Alt+D`).
- Package Windows app as a single MSIX/InnoSetup installer with Explorer shell extension & startup service.
