import SwiftUI

struct ComingSoonModule: AppModule {
    let id: String
    let title: String
    let systemImage: String
    let version: String
    let badge: String? = nil

    var subtitle: String? { "Coming in \(version)." }

    @MainActor func makeView(context: AppContext) -> AnyView {
        AnyView(ComingSoonView(title: title, systemImage: systemImage, version: version))
    }
}

private struct ComingSoonView: View {
    let title: String
    let systemImage: String
    let version: String

    var body: some View {
        VStack(spacing: 14) {
            Image(systemName: systemImage)
                .font(.system(size: 36, weight: .medium))
                .foregroundStyle(ForestTheme.lime)
            Text("Coming in \(version)")
                .font(ForestTheme.heading)
            Text("\(title) is planned for a future ForestRoute update.")
                .foregroundStyle(ForestTheme.muted)
                .multilineTextAlignment(.center)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .forestModuleCard()
        .accessibilityElement(children: .combine)
    }
}
