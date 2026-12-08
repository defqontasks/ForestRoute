import SwiftUI

struct SystemHealthModule: AppModule {
    let id = "system-health"
    let title = "System Health"
    let systemImage = "heart.text.square"
    let badge: String? = nil
    let subtitle: String? = "Live, on-device system activity"

    @MainActor func makeView(context: AppContext) -> AnyView { AnyView(SystemHealthView()) }
}
