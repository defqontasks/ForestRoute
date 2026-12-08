import SwiftUI
struct VaultModule: AppModule {
    let id = "vault"; let title = "Vault"; let systemImage = "lock.shield"; let badge: String? = "BETA"
    func makeView(context: AppContext) -> AnyView { AnyView(VaultView(model: context.vault)) }
}
