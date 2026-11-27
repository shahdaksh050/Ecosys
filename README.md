# Ecosys — Native-Grade Windows 11 + iPhone Continuity Suite

**Ecosys** brings macOS + iPhone Continuity features into a single unified **Windows 11 (`.NET 8 WinUI 3`)** and **iOS 18+ (`Swift 6 / SwiftUI`)** application—eliminating fragmented workarounds.

---

## Two Modes of Operation

### 1. Zero-App Native Mode (Windows App Only)
Works directly with built-in iOS Bluetooth & AirPlay protocols—**no iOS app installation required**:
- **BLE ANCS Notifications + 2FA OTP Auto-Copier:** Pairs over Bluetooth LE to mirror iPhone notifications and automatically extract 4–8 digit SMS/app 2FA codes to your Windows clipboard.
- **iPhone Screen & Audio Mirroring:** Built-in AirPlay 2 receiver (`AirPlayMirrorService`, drop `uxplay.exe` into `Native/`).
- **BLE Mouse & Keyboard Control:** Windows acts as a standard Bluetooth LE HID peripheral (`BleHidService`) so mouse/keyboard input inside the Mirror window controls your iPhone.

### 2. Full-Ecosystem Mode (Windows + iOS Companion App)
Adds Apple-sandboxed cross-device features over encrypted local Wi-Fi (`X25519` + `AES-256-GCM`):
- **True AirDrop:** Zero-prompt trusted file/photo transfers, Windows Explorer right-click menu (*"AirDrop to iPhone"*), floating drop-zone, and 1-tap iOS Share Extension (`EcosysShare`).
- **Universal Clipboard & 1-Tap Handoff:** E2EE clipboard sync + Action Button / Back Tap `AppIntents` + instant URL opening.
- **Document Scanner & Sketch Pad:** `VisionKit` PDF scanner & `PencilKit` canvas.
- **Bidirectional Focus Mode Sync:** Syncs iOS Focus / Do Not Disturb with Windows 11 via Apple Shortcuts Automations.

---

## Repository Structure

```text
Ecosys/
├── README.md                              # Project overview & quick start
├── docs/                                  # Architecture & research docs
│   ├── ECOSYSTEM_GAP_ANALYSIS.md          # macOS vs Windows feature matrix
│   ├── PROJECT_BLUEPRINT.md               # System & protocol design
│   └── IMPLEMENTATION_PLAN.md             # Phased roadmap & GitHub references
├── shared/                                # Cross-platform protocol contracts
│   ├── EcosysProtocol.cs                  # Shared C# message records
│   └── schemas/                           # JSON schemas & canonical test vectors
├── windows-app/                           # Windows 11 Solution (.NET 8 + WinUI 3)
│   ├── Ecosys.sln                         # Main Visual Studio / dotnet solution
│   ├── Ecosys.Core/                       # Crypto (X25519/AES-GCM), mDNS, Pairing, OTP, Trust
│   ├── Ecosys.Transport/                  # WebSocket server/client & Named-Pipe IPC
│   ├── Ecosys.BleAncs/                    # BLE ANCS client, BLE HID peripheral, AirPlay bridge
│   ├── Ecosys.AirDrop/                    # Chunked LAN AirDrop server/client & Explorer menu
│   ├── Ecosys.App/                        # WinUI 3 macOS-inspired UI & system tray app
│   └── Ecosys.Core.Tests/                 # 60 unit & contract tests
├── ios-app/                               # iOS 18+ Swift 6 / SwiftUI Project (XcodeGen)
│   ├── project.yml                        # XcodeGen spec
│   ├── Ecosys/                            # Main app (Views, Services, Models)
│   ├── EcosysShare/                       # 1-tap Share Extension ("Send to PC")
│   ├── EcosysIntents/                     # Action Button & Focus Shortcuts AppIntents
│   └── Packages/EcosysCore/               # Swift Package (Crypto, Envelope, OTP, Tests)
├── tests/
│   └── Ecosys.E2E.Tests/                  # End-to-end loopback, IPC & pipeline tests
└── .github/workflows/
    ├── ios-ipa.yml                        # macOS CI to build .ipa for AltStore/Sideloadly
    ├── windows-build.yml                  # Windows CI build
    └── windows-ci.yml                     # Windows CI tests
```

---

## Quick Start

### Run the Windows App
```powershell
# Launch the compiled Release binary
.\windows-app\Ecosys.App\bin\x64\Release\net8.0-windows10.0.22621.0\Ecosys.App.exe
```

### Build & Run All Tests
```powershell
# Build full Windows solution
dotnet build windows-app\Ecosys.sln -c Release -p:Platform=x64

# Run Core unit tests (60 tests)
dotnet test windows-app\Ecosys.Core.Tests\Ecosys.Core.Tests.csproj -c Release

# Run E2E tests (6 tests)
dotnet test tests\Ecosys.E2E.Tests\Ecosys.E2E.Tests.csproj -c Release -p:Platform=x64
```

### Build & Install the iOS App (No Mac Needed)
1. Push this repository to GitHub.
2. Run the **iOS IPA** workflow ([.github/workflows/ios-ipa.yml](.github/workflows/ios-ipa.yml)) from the **Actions** tab.
3. Download the `.ipa` artifact and sideload it to your iPhone using **AltStore** or **Sideloadly**.
