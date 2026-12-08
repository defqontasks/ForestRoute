import SwiftUI

struct LeftoversModule: AppModule {
    let id = "leftovers"
    let title = "Leftovers"
    let systemImage = "shippingbox"
    let badge: String? = nil

    func makeView(context: AppContext) -> AnyView {
        AnyView(LeftoversView(model: context.leftovers))
    }
}
