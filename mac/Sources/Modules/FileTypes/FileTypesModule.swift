import SwiftUI

struct FileTypesModule: AppModule {
    let id = "file-types"
    let title = "File Types"
    let systemImage = "chart.pie"
    let badge: String? = nil

    @MainActor func makeView(context: AppContext) -> AnyView {
        AnyView(FileTypesView(context: context, results: context.scanResults))
    }
}
