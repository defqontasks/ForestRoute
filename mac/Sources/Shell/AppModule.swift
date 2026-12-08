import SwiftUI

protocol AppModule {
    var id: String { get }
    var title: String { get }
    var systemImage: String { get }
    var subtitle: String? { get }
    var badge: String? { get }

    @MainActor func makeView(context: AppContext) -> AnyView
}

extension AppModule {
    var subtitle: String? { nil }
}
