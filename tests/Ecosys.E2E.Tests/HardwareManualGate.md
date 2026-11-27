# Ecosys Hardware-in-the-Loop Manual Verification Gate

This checklist covers physical RF, BLE radio, AirPlay 2 FairPlay/LAN streaming, and iOS device interactions that cannot be exercised in headless Windows CI or without a physical iPhone + Windows 11 Bluetooth/Wi-Fi adapter.

Every automated opaque-box protocol, crypto, IPC, BLE GATT byte-stream, schema, and static HIG/CI check runs locally via `dotnet test tests\Ecosys.E2E.Tests\Ecosys.E2E.Tests.csproj`. This document gates final physical sign-off on real devices.

---

## 0. Physical Test Bench Prerequisites

- [ ] **Windows Host:** Windows 11 (x64, build >= 22621), Bluetooth 5.0+ LE adapter enabled, Wi-Fi connected to same LAN/VLAN as iPhone (mDNS UDP port 5353 unfiltered).
- [ ] **iPhone:** iOS 18.0+ physical device with `Ecosys` + `EcosysShare` `.ipa` (built by `.github/workflows/ios-ipa.yml`) sideloaded via AltStore or Sideloadly using `group.com.ecosys.app`.
- [ ] **Windows Build:** `Ecosys.Tray.exe` and `Ecosys.UI.exe` running (or installed via MSIX/InnoSetup package), plus `ecosys-shell-ext` registered for Explorer menu tests.
- [ ] **Permissions Granted on iOS:** Local Network (`_ecosys._tcp`), Camera (QR & VisionKit), Photos (Read/Add), Bluetooth, Notifications.

---

## Gate H1 — mDNS Discovery & QR Pairing (`F5`, `F2`, `F3`)

- [ ] **H1.1 LAN Discovery:** Start `Ecosys` on Windows and open iOS `Ecosys` app. Confirm Windows advertises `_ecosys._tcp` and iPhone discovers it within 5 seconds on the LAN.
- [ ] **H1.2 QR Scan & X25519 Handshake:** Display QR URI (`ecosys://pair?v=1&id=...&pk=...&code=...`) in Windows `Ecosys.UI` Pairing view. Scan with iPhone camera. Confirm 6-digit verification code matches on both screens and pairing completes over TLS 1.3 WSS (`pair.hello` -> `pair.confirm`).
- [ ] **H1.3 Persistent Trust:** Restart both Windows `Ecosys.Tray` and iOS `Ecosys`. Confirm devices reconnect automatically without re-scanning QR (DPAPI / Keychain persistence).

## Gate H2 — True AirDrop & Share Extension (`F6`, `F7`, `F8`)

- [ ] **H2.1 Windows Explorer Right-Click:** Right-click 3 files (`.jpg`, `.mp4`, `.pdf`) in Windows Explorer -> click *"AirDrop to iPhone"*. Confirm zero-prompt auto-accept on trusted iPhone, photo/video saved directly to `PHPhotoLibrary`, and PDF saved to Files (`Ecosys/`).
- [ ] **H2.2 Floating Drop-Zone:** Drag a mixed folder/file batch onto the translucent Mica Floating Drop-Zone. Confirm live progress bar and exact SHA-256 arrival on iPhone.
- [ ] **H2.3 iOS `EcosysShare` Extension:** Open Photos on iPhone -> Share -> `EcosysShare` -> tap paired PC. Confirm zero-prompt auto-save into Windows `Downloads\Ecosys\` (or configured folder).

## Gate H3 — Bidirectional 1-Tap Handoff (`F9`)

- [ ] **H3.1 Safari URL -> Windows:** From Safari Share Sheet -> `EcosysShare` -> *Handoff to PC*. Confirm URL opens in Windows default browser within 2 seconds.
- [ ] **H3.2 Apple Maps -> Windows:** Share an Apple Maps location -> *Handoff to PC*. Confirm location opens on Windows.
- [ ] **H3.3 Windows -> iPhone:** Trigger `HandoffUrl` from Windows tray/UI. Confirm iPhone opens or prompts banner to launch link.

## Gate H4 — BLE ANCS Notifications & 2FA OTP Auto-Copier (`F10`, `F11`, `F12`, `F13`)

- [ ] **H4.1 Windows-iPhone BLE Pairing:** Pair iPhone and Windows 11 via Bluetooth settings and confirm Windows `Ecosys.BleAncs` subscribes to ANCS (`7905F431-B5CE-4E99-A40F-4B1E122D00D0`).
- [ ] **H4.2 Desktop Toast & Dismiss Sync:** Send a test message to iPhone. Confirm macOS-style Windows 11 toast banner appears with app name/title/body. Click *Dismiss* (`Negative` `0x01`) on Windows and verify notification clears from iPhone Lock Screen / Notification Center.
- [ ] **H4.3 2FA OTP Auto-Copier:** Receive real SMS 2FA message (e.g. `"Your code is 482910"`). Confirm Windows clipboard immediately contains `482910` (`Ctrl+V` pastes it cleanly) and confirmation toast appears.
- [ ] **H4.4 Sleep/Wake Reconnect Watchdog:** Put Windows PC to Sleep for 30 seconds, wake up, and send another iPhone notification. Confirm ANCS reconnects automatically without restarting `Ecosys.Tray`.
- [ ] **H4.5 Focus Suppression:** Enable Windows Focus / Do Not Disturb. Send social notification to iPhone. Confirm desktop toast popup is suppressed while notification still records in Ecosys Notifications feed.

## Gate H5 — Universal Clipboard & Bidirectional Focus Sync (`F14`, `F15`)

- [ ] **H5.1 Windows -> iOS Clipboard:** Copy text and a PNG screenshot (`Win+Shift+S`) on Windows. Run iOS Action Button / Back Tap / Shortcuts `AppIntent` or open `Ecosys` foreground. Confirm `UIPasteboard` contains exact text / PNG with zero infinite echo loop.
- [ ] **H5.2 iOS -> Windows Clipboard:** Copy text on iPhone and trigger `Ecosys` clipboard push (`AppIntent` or foreground). Confirm `Ctrl+V` on Windows pastes it cleanly.
- [ ] **H5.3 Bidirectional Focus Sync:** Toggle "Work" Focus on iPhone (with Shortcuts Focus Automation calling `SetFocusStateIntent`). Confirm Windows 11 Focus/DND activates. Toggle Focus off on Windows and verify sync state updates on iPhone.

## Gate H6 — Embedded iPhone Mirroring & BLE HOGP HID (`F16`, `F17`)

- [ ] **H6.1 AirPlay 2 Embedded Stream:** Start Mirroring from `Ecosys.UI`. Connect iPhone Screen Mirroring to PC. Confirm live H.264/HEVC video and AAC audio render inside the single iPhone-bezel WinUI 3 window (no external UxPlay console/window).
- [ ] **H6.2 BLE HOGP Mouse & Keyboard (`0x1812`):** Connect iPhone to Windows BLE HID peripheral. While Mirroring window has focus, move mouse, scroll, type text, and press `Ctrl+C` / `Ctrl+V` (mapped to `Cmd+C` / `Cmd+V`).
- [ ] **H6.3 Focus Release:** Click outside the Mirroring window (e.g., into Notepad). Confirm BLE HID capture immediately releases so Windows keyboard/mouse return to normal desktop use.
- [ ] **H6.4 Locked Screen Guidance:** Lock iPhone during mirroring and confirm clear unlocked-iPhone prompt appears.

## Gate H7 — Continuity Scanner & Sketch Pad (`F18`)

- [ ] **H7.1 Document Scanner (`Ctrl+Alt+S`):** Press `Ctrl+Alt+S` on Windows. Confirm iPhone opens `VNDocumentCameraViewController`. Scan 2 pages -> tap Save. Confirm multi-page PDF arrives on Windows target folder/clipboard.
- [ ] **H7.2 Sketch Pad (`Ctrl+Alt+D`):** Press `Ctrl+Alt+D` on Windows. Confirm iPhone opens `PKCanvasView`. Draw a sketch -> tap Done. Confirm transparent PNG is placed onto Windows clipboard.

## Gate H8 — HIG Adaptive Theme, Accessibility & Packaging (`F19`, `F20`)

- [ ] **H8.1 Adaptive Light/Dark:** Switch Windows 11 and iOS between Light and Dark modes. Confirm Mica/vibrancy surfaces, contrast, and typography adapt smoothly on both platforms.
- [ ] **H8.2 iOS Accessibility:** Enable VoiceOver, Dynamic Type (AX3), and Reduced Motion on iPhone. Confirm all controls have labels, layouts remain unclipped, and animations degrade gracefully.
- [ ] **H8.3 Clean Installer & Uninstall:** Install via MSIX / InnoSetup on clean Windows user profile, verify Explorer context menu & Tray autostart, then uninstall cleanly with zero leftover pipe/registry artifacts.

---

## Sign-Off Log

| Gate | Tester | Date (UTC) | Device / OS Builds | Result (PASS/FAIL) | Notes |
|---|---|---|---|---|---|
| H1–H3 | | | | | |
| H4–H5 | | | | | |
| H6–H8 | | | | | |
