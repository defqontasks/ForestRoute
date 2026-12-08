import SwiftUI

struct InternetBoosterModule: AppModule {
    let id = "internet-booster"
    let title = "Internet Booster"
    let systemImage = "network"
    let badge: String? = nil
    let subtitle: String? = "Local network settings, explained without performance claims"
    @MainActor func makeView(context: AppContext) -> AnyView { AnyView(InternetBoosterView()) }
}
