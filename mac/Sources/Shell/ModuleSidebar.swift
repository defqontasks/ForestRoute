import SwiftUI

struct ModuleSidebar: View {
    @Binding var selectedModuleID: String?
    @AppStorage("forestRoute.sidebar.diskCleanerExpanded") private var diskCleanerExpanded = true
    private static let art = AppResource.image(named: "sidebar-forest", extension: "png")
    private static let icon = AppIcon.image

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: 10) {
                    if let icon = Self.icon {
                        Image(nsImage: icon)
                            .resizable()
                            .interpolation(.high)
                            .frame(width: 34, height: 34)
                            .accessibilityHidden(true)
                    }
                    Text("ForestRoute").font(ForestTheme.brand)
                    Text("BETA").font(ForestTheme.caption).padding(.horizontal, 5).padding(.vertical, 2).background(ForestTheme.amber.opacity(0.2), in: Capsule())
                }
                .padding(.horizontal, 8)
                .padding(.bottom, 21)

                ForEach(ModuleRegistry.sections()) { section in
                    if section.isCollapsible {
                        collapsibleSection(section)
                    } else if let module = section.modules.first {
                        moduleRow(module, isSection: true)
                    }
                }
            }
            .padding(15)
        }
        .scrollIndicators(.hidden)
        .background(alignment: .bottom) {
            if let art = Self.art {
                Image(nsImage: art)
                    .resizable()
                    .scaledToFill()
                    .frame(width: ForestTheme.sidebarWidth, height: 360)
                    .clipped()
                    .mask(LinearGradient(stops: [.init(color: .clear, location: 0),
                                                  .init(color: .black, location: 0.34)],
                                          startPoint: .top, endPoint: .bottom))
                    // Decorative art must not cover the lower module buttons.
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
            }
        }
        .background(ForestTheme.sidebar)
        .overlay(alignment: .trailing) {
            Rectangle().fill(ForestTheme.border).frame(width: 1).allowsHitTesting(false)
        }
    }

    @ViewBuilder
    private func collapsibleSection(_ section: ModuleRegistry.Section) -> some View {
        Button {
            diskCleanerExpanded.toggle()
        } label: {
            HStack(spacing: 8) {
                Image(systemName: diskCleanerExpanded ? "chevron.down" : "chevron.right")
                    .font(.system(size: 10, weight: .bold))
                    .frame(width: 12)
                Image(systemName: section.systemImage).frame(width: 18)
                Text(section.title)
                Spacer(minLength: 0)
            }
            .fontWeight(.semibold)
            .foregroundStyle(ForestTheme.text)
            .padding(.horizontal, 7)
            .frame(height: 32)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(section.title)
        .accessibilityValue(diskCleanerExpanded ? "Expanded" : "Collapsed")

        if diskCleanerExpanded {
            ForEach(section.modules, id: \.id) { module in
                moduleRow(module, isSection: false)
            }
        }
    }

    private func moduleRow(_ module: any AppModule, isSection: Bool) -> some View {
        let selected = selectedModuleID == module.id
        return Button {
            selectedModuleID = module.id
        } label: {
            HStack(spacing: 12) {
                if isSection {
                    Image(systemName: module.systemImage).frame(width: 18)
                }
                Text(module.title)
                Spacer(minLength: 0)
                if let badge = module.badge { Text(badge).font(ForestTheme.caption) }
            }
            .fontWeight(selected ? .semibold : (isSection ? .semibold : .medium))
            .foregroundStyle(selected ? ForestTheme.text : ForestTheme.muted)
            .padding(.leading, isSection ? 13 : 37)
            .padding(.trailing, 13)
            .frame(height: 36)
            .background {
                if selected {
                    ForestTheme.controlShape
                        .fill(.linearGradient(colors: [ForestTheme.selectedTop, ForestTheme.selectedBottom],
                                              startPoint: .top, endPoint: .bottom))
                        .shadow(color: ForestTheme.green.opacity(0.35), radius: 7)
                        .overlay { ForestTheme.controlShape.strokeBorder(ForestTheme.lime.opacity(0.85)) }
                }
            }
            .contentShape(ForestTheme.controlShape)
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }
}
