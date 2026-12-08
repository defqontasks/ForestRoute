import SwiftUI

struct CompareModule: AppModule {
    let id = "compare"
    let title = "Compare"
    let systemImage = "arrow.left.arrow.right"
    let badge: String? = nil

    func makeView(context: AppContext) -> AnyView {
        AnyView(CompareView(results: context.scanResults))
    }
}
