import SwiftUI

struct DiskUsageModule: AppModule {
    let id = "disk-usage"
    let title = "Explorer"
    let subtitle: String? = "Explore your disk space and find what's taking up room."
    let systemImage = "internaldrive"
    let badge: String? = nil

    @MainActor func makeView(context: AppContext) -> AnyView {
        AnyView(DiskUsageView(context: context, results: context.scanResults))
    }
}
