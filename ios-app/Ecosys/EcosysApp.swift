import SwiftUI
import BackgroundTasks

@main
struct EcosysApp: App {
    @StateObject private var services = EcosysServiceLocator.shared

    init() {
        BGTaskScheduler.shared.register(
            forTaskWithIdentifier: "com.ecosys.connection-maintenance",
            using: nil
        ) { task in
            task.setTaskCompleted(success: true)
        }
    }

    var body: some Scene {
        WindowGroup {
            ContentView()
                .environmentObject(services)
                .onAppear {
                    services.startServices()
                }
        }
    }
}
