import SwiftUI

struct OldFilesModule: AppModule {
    let id = "old-files"
    let title = "Old Files"
    let systemImage = "clock.arrow.circlepath"
    let badge: String? = nil

    @MainActor func makeView(context: AppContext) -> AnyView {
        AnyView(OldFilesView(context: context, results: context.scanResults))
    }
}
