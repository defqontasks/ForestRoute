import SwiftUI

struct StartupAppsModule: AppModule {
    let id = "startup-apps"
    let title = "Startup & Apps"
    let systemImage = "power"
    let badge: String? = nil
    let subtitle: String? = "Login items, launch services, and installed apps — on this Mac only"
    @MainActor func makeView(context: AppContext) -> AnyView { AnyView(StartupAppsView(context: context)) }
}
