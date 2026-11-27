# WinContinuity — Native-Grade Windows + iPhone Ecosystem Suite

> **Vision:** Do **not** settle for clunky, fragmented, "mid-tier" workarounds like LocalSend or Microsoft Phone Link. Build a **single, unified, macOS-grade Continuity suite** for **Windows 11 + iPhone (iOS 18+)** that replicates Apple's ecosystem as closely as technically possible.

---

## 1. Unified Architecture Overview

```
+---------------------------------------+       BLE Proximity + ANCS + HID          +---------------------------------------+
|          iPhone (iOS 18+)             | <---------------------------------------> |         Windows 11 PC                 |
|  Swift 6 + SwiftUI + AppIntents       |                                           |  .NET 8 Native Service + WinUI 3        |
|                                       |       mDNS + QUIC / TLS WebSocket         |                                       |
|  - True AirDrop (Zero-Prompt Trusted) | <=======================================> |  - Explorer Context Menu & Drop Zone  |
|  - AirPlay Stream + BT HID Control    |                                           |  - D3D11/12 Mirroring Window + HID    |
|  - VisionKit Scanner & PencilKit Pad  |       HFP Audio + ANCS + Optional Relay   |  - macOS-style Toasts & OTP Auto-Copy |
|  - Share Extension (1-Tap Handoff)    | <---------------------------------------> |  - Focus/DND Sync & Clipboard Engine  |
+---------------------------------------+                                           +---------------------------------------+
```

---

## 2. Core Modules (Replicating macOS "As-Is")

### Module 1: True AirDrop (Zero-Friction File & Photo Transfer)
- **Why LocalSend isn't enough:** LocalSend requires manually opening the app on both sides, tapping accept prompts, and lacks Windows Explorer drag-and-drop / right-click integration.
- **Our Implementation:**
  - **Windows -> iPhone:** Right-click any file in Windows Explorer (*"AirDrop to iPhone"*) OR drag-and-drop onto a sleek floating desktop drop-target (which appears via BLE proximity). Transfers immediately over QUIC/TLS; wakes iOS app via silent/local push; **auto-accepts** for your trusted paired device and **auto-saves** photos/videos directly to `PHPhotoLibrary` (Camera Roll) or documents to Files.
  - **iPhone -> Windows:** 1-tap from iOS Share Sheet (*"Send to PC"*), auto-accepts on Windows, saves to Downloads (or opens immediately if it's a URL/image/PDF), with a macOS-style completion chime & toast.

### Module 2: True iPhone Mirroring (Video + Audio + Mouse/Keyboard Control)
- **Why standalone AirPlay receivers aren't enough:** UxPlay/AirServer are view-only; commercial mirroring apps are bloated, watermarked, or subscription-locked.
- **Our Implementation:**
  - Embed a **Direct3D 11/12 AirPlay Receiver** (60fps, low-latency H.264/HEVC + AAC audio) inside a sleek, borderless iPhone-framed WinUI 3 window.
  - Pair Windows as a **Bluetooth LE HID (Keyboard + Mouse/Trackpad)** peripheral to the iPhone so clicking, scrolling, and typing inside the mirrored Windows window directly controls the iPhone.
  - *Honest iOS Constraint:* Unlike macOS Sequoia (which uses a private `CoreContinuity` entitlement to keep the iPhone screen locked/dark), iOS requires the phone to be unlocked for third-party AirPlay + Bluetooth HID control.

### Module 3: Native-Grade Calls, Notifications & 2FA OTP Engine (Replacing Phone Link)
- **Why Phone Link isn't enough:** Frequent BLE dropouts, stripped notifications, no 2FA OTP auto-copy, no inline actions, clunky UI.
- **Our Implementation:**
  - **Windows BLE ANCS + HFP Engine:** Custom `Windows.Devices.Bluetooth` GATT client for Apple Notification Center Service (ANCS) with aggressive auto-reconnect, native macOS-style Windows 11 notification banners, and synced `Positive`/`Negative` dismiss actions.
  - **Instant SMS 2FA OTP Auto-Copy:** Deterministic regex parser extracts verification codes from incoming SMS/Messages ANCS notifications -> **auto-copies to Windows clipboard** + shows toast.
  - **Optional Mac/Apple-Auth iMessage Relay:** Because iOS sandboxes `sms.db` and blocks third-party apps from reading message history or group MMS, we include an optional relay adapter (compatible with Mac-hosted/OpenBubbles-style auth) for users who want 100% full iMessage history, group chats, and tapbacks.

### Module 4: Universal Clipboard (Zero-Cloud E2EE)
- **Windows -> iPhone:** Instant push over LAN WebSocket.
- **iPhone -> Windows:** Instant sync via **Action Button / Back Tap `AppIntent`**, Share Sheet, or active foreground/PiP mode (working cleanly around iOS's background `UIPasteboard` restriction).

### Module 5: Continuity Camera (Webcam + Document Scanner + Sketch)
- **Document Scanner & Photo:** Windows hotkey (`Ctrl+Alt+S`) or Explorer context menu wakes iPhone -> opens `VNDocumentCameraViewController` (VisionKit) -> auto-crops/OCRs and drops PDF/PNG straight into your Windows clipboard or active folder.
- **Sketch / Markup:** Windows hotkey (`Ctrl+Alt+D`) opens `PencilKit` canvas on iPhone -> exports transparent PNG/SVG straight to Windows clipboard.
- **Webcam:** Optional low-latency USB/Wi-Fi `AVCaptureSession` stream exposed as a Windows virtual camera.

### Module 6: Bidirectional Focus Mode & Instant Handoff
- **Focus / DND Sync:** iOS Shortcuts Focus Automation ↔ Windows 11 Focus/Do Not Disturb over LAN.
- **Instant Handoff:** 1-tap Share Extension sends active Safari URL, Apple Maps location, or text to open immediately on Windows (and vice versa via Windows hotkey).

---

## 3. Repository Structure (Proposed)

```text
d:\Download\Ecosys\
├── ECOSYSTEM_GAP_ANALYSIS.md      # Complete feature matrix & existing tool guide
├── PROJECT_BLUEPRINT.md           # This architecture & implementation plan
├── windows-agent/                 # C# / .NET 8 Windows Tray + ANCS BLE + WinUI 3
│   ├── WinContinuity.Core/        # mDNS, WebSocket TLS server, E2EE, OTP parser
│   ├── WinContinuity.BleAncs/     # Windows BLE GATT ANCS client
│   └── WinContinuity.Tray/        # Tray UI, Toasts, Global Hotkeys, Clipboard
├── ios-app/                       # Swift 6 / SwiftUI Xcode Project
│   ├── WinContinuity/             # Main app, VisionKit Scanner, PencilKit, mDNS
│   ├── WinContinuityShare/        # Share Extension for URL/File/Text Handoff
│   └── WinContinuityIntents/      # AppIntents for Focus Sync & Action Button Clipboard
└── shared/                        # Shared JSON/Protobuf message schemas
```

---

## 4. Technical Constraints & iOS Reality Checks

1. **Background Execution on iOS:** iOS suspends third-party apps shortly after backgrounding.
   - **Mitigation:** Passive features (Notifications + 2FA OTPs) use **BLE ANCS** which requires **zero** background iOS app execution. Active features (Scanner, Sketch, Clipboard) use **iOS Share Extensions**, **AppIntents / Shortcuts**, and **Local/Push Notifications** to wake the app on demand.
2. **Code Signing & Distribution:**
   - Building & sideloading the iOS app on Windows is possible via **AltStore / Sideloadly** or **macOS/Xcode Cloud CI** (GitHub Actions macOS runner) for TestFlight/IPA builds.
3. **What We Explicitly Will NOT Rebuild:**
   - **AirDrop** -> Use **LocalSend**.
   - **AirPlay** -> Use **UxPlay Desktop**.
   - **Webcam** -> Use **Camo / DroidCam**.
   - **AirPods** -> Use **MagicPods**.
   - **iCloud Drive/Photos/Passwords** -> Use **iCloud for Windows**.
