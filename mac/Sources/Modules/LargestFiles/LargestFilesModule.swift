import SwiftUI

struct LargestFilesModule: AppModule {
    let id = "largest-files"
    let title = "Largest Files"
    let systemImage = "doc.text.magnifyingglass"
    let badge: String? = nil

    @MainActor func makeView(context: AppContext) -> AnyView {
        AnyView(LargestFilesView(context: context, results: context.scanResults))
    }
}
