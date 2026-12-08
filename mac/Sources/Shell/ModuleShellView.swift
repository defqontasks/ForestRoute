import SwiftUI

struct ModuleShellView: View {
    let context: AppContext
    @Binding var selectedModuleID: String?

    private var showsFullDiskAccessGate: Bool {
        context.requiresFullDiskAccess && ModuleRegistry.diskCleanerModules.contains { $0.id == selectedModuleID }
    }
    private var isToolkitModule: Bool {
        ["system-health", "startup-apps", "battery", "internet-booster", "privacy", "vault"].contains(selectedModuleID ?? "")
    }

    var body: some View {
        NavigationSplitView {
            ModuleSidebar(selectedModuleID: $selectedModuleID)
                .navigationSplitViewColumnWidth(ForestTheme.sidebarWidth)
        } detail: {
            Group {
                if showsFullDiskAccessGate {
                    FullDiskAccessGateView(context: context)
                } else if let module = ModuleRegistry.module(withID: selectedModuleID) {
                    VStack(alignment: .leading, spacing: 14) {
                        if !isToolkitModule { VStack(alignment: .leading, spacing: 4) {
                            Text(module.title)
                                .font(ForestTheme.title)
                                .accessibilityAddTraits(.isHeader)
                            if let subtitle = module.subtitle {
                                Text(subtitle).foregroundStyle(ForestTheme.muted)
                            }
                        } }
                        module.makeView(context: context)
                            .frame(maxWidth: .infinity, maxHeight: .infinity)
                            .id(module.id)
                    }
                    .padding(ForestTheme.pageInset)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(ForestTheme.window)
            .navigationTitle("ForestRoute  BETA")
            .toolbar {
                ToolbarItem {
                    ScanReportExport(results: context.scanResults, leftovers: context.leftovers)
                }
            }
        }
        .navigationSplitViewStyle(.balanced)
        .toolbarBackground(ForestTheme.window, for: .windowToolbar)
        .toolbarBackground(.visible, for: .windowToolbar)
        .forestAppearance()
        .task {
            await context.refreshFullDiskAccess()
        }
    }
}
