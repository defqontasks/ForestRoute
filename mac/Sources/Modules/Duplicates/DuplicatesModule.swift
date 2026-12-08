import SwiftUI

struct DuplicatesModule: AppModule {
    let id = "duplicates"
    let title = "Duplicates"
    let systemImage = "doc.on.doc"
    let badge: String? = nil

    func makeView(context: AppContext) -> AnyView {
        AnyView(DuplicatesView(context: context, scanResults: context.scanResults, model: context.duplicates))
    }
}
