import SwiftUI

struct VisualMapModule: AppModule {
    let id = "visual-map"
    let title = "Visual Map"
    let systemImage = "square.grid.3x3.fill"
    let badge: String? = nil

    @MainActor func makeView(context: AppContext) -> AnyView {
        AnyView(VisualMapView(context: context, results: context.scanResults))
    }
}
