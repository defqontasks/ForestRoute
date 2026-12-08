import SwiftUI

struct PrivacyModule: AppModule {
    let id = "privacy"
    let title = "Privacy"
    let systemImage = "hand.raised"
    let badge: String? = nil

    func makeView(context: AppContext) -> AnyView {
        AnyView(PrivacyView(model: context.privacy))
    }
}
