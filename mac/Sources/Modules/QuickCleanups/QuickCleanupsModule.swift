import SwiftUI

struct QuickCleanupsModule: AppModule {
    let id = "quick-cleanups"
    let title = "Quick Cleanups"
    let systemImage = "sparkles"
    let badge: String? = nil

    func makeView(context: AppContext) -> AnyView {
        AnyView(QuickCleanupsView(model: context.quickCleanups))
    }
}
