import SwiftUI

struct ContentView: View {
    var body: some View {
        TabView {
            HomeView()
                .tabItem {
                    Label("Home", systemImage: "house.fill")
                }

            AirDropView()
                .tabItem {
                    Label("AirDrop", systemImage: "arrow.up.arrow.down.circle.fill")
                }

            SettingsView()
                .tabItem {
                    Label("Settings", systemImage: "gear")
                }
        }
        .tint(.blue)
    }
}

#Preview {
    ContentView()
        .environmentObject(EcosysServiceLocator.shared)
}
