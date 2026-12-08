import SwiftUI

struct BatteryModule: AppModule {
    let id = "battery"
    let title = "Battery"
    let systemImage = "battery.100percent"
    let badge: String? = nil
    let subtitle: String? = "Local battery and power-adapter status"
    @MainActor func makeView(context: AppContext) -> AnyView { AnyView(BatteryView()) }
}
