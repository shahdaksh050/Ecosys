import AppIntents
import UIKit

struct PushClipboardIntent: AppIntent {
    static var title: LocalizedStringResource = "Push Clipboard to PC"
    static var description = IntentDescription("Sends your iPhone clipboard to your paired Ecosys Windows PC.")

    @MainActor
    func perform() async throws -> some IntentResult & ProvidesDialog {
        EcosysServiceLocator.shared.clipboardSync.pushClipboardToPC()
        return .result(dialog: "Clipboard pushed to Windows PC.")
    }
}

struct GetClipboardIntent: AppIntent {
    static var title: LocalizedStringResource = "Get Clipboard from PC"
    static var description = IntentDescription("Reads the latest synced clipboard text from your Windows PC.")

    @MainActor
    func perform() async throws -> some IntentResult & ReturnsValue<String> {
        let text = UIPasteboard.general.string ?? ""
        return .result(value: text)
    }
}

struct SyncFocusIntent: AppIntent {
    static var title: LocalizedStringResource = "Sync Focus Mode to PC"
    static var description = IntentDescription("Syncs your iPhone Focus / Do Not Disturb state to Windows 11.")

    @Parameter(title: "Focus Active")
    var isActive: Bool

    @Parameter(title: "Focus Name", default: "Do Not Disturb")
    var focusName: String

    @MainActor
    func perform() async throws -> some IntentResult {
        EcosysServiceLocator.shared.focusSyncEnabled = isActive
        return .result()
    }
}

struct EcosysShortcuts: AppShortcutsProvider {
    static var appShortcuts: [AppShortcut] {
        AppShortcut(
            intent: PushClipboardIntent(),
            phrases: [
                "Push clipboard to PC with \(.applicationName)",
                "Send clipboard to Windows with \(.applicationName)"
            ],
            shortTitle: "Push Clipboard",
            systemImageName: "doc.on.clipboard"
        )
        AppShortcut(
            intent: SyncFocusIntent(),
            phrases: [
                "Sync Focus with \(.applicationName)"
            ],
            shortTitle: "Sync Focus",
            systemImageName: "moon.fill"
        )
    }
}
