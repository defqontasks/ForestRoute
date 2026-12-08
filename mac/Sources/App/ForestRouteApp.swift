import SwiftUI

@main
struct ForestRouteApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @StateObject private var context = AppContext()
    @State private var launchScanURL = Self.scanURL(from: CommandLine.arguments)

    init() {
        LeftoversCommand.runIfRequested()
        ScanBenchmark.runIfRequested()
    }

    var body: some Scene {
        Window("ForestRoute", id: "main") {
            ModuleShellView(context: context, selectedModuleID: $context.selectedModuleID)
                .frame(minWidth: 980, minHeight: 610)
                .task {
                    await context.refreshFullDiskAccess()
                    guard let launchScanURL else { return }
                    self.launchScanURL = nil
                    context.selectedRootURL = launchScanURL
                    _ = try? await context.scanSelectedRoot()
                }
        }
        .defaultSize(width: 1280, height: 800)
        .commands {
            CommandGroup(replacing: .appInfo) {
                Button("About ForestRoute") {
                    if let version = Bundle.main.object(forInfoDictionaryKey: "FRDisplayVersion") as? String {
                        NSApp.orderFrontStandardAboutPanel(options: [.applicationVersion: version, .version: ""])
                    } else {
                        NSApp.orderFrontStandardAboutPanel(nil)
                    }
                }
            }
            CommandGroup(after: .saveItem) {
                DiskUsageExport(results: context.scanResults)
                ScanReportExport(results: context.scanResults, leftovers: context.leftovers)
            }
            CommandMenu("Modules") {
                ForEach(Array(ModuleRegistry.diskCleanerModules.enumerated()), id: \.element.id) { index, module in
                    Button(module.title) {
                        context.selectedModuleID = module.id
                    }
                    .keyboardShortcut(KeyEquivalent(Character(String(index + 1))), modifiers: .command)
                }
            }
        }
        Settings { ScanSettingsView() }
    }

    private static func scanURL(from arguments: [String]) -> URL? {
        guard let flag = arguments.dropFirst().firstIndex(of: "--scan"),
              flag + 1 < arguments.endIndex,
              !arguments[flag + 1].isEmpty else { return nil }

        let path = (arguments[flag + 1] as NSString).expandingTildeInPath
        return URL(fileURLWithPath: path, isDirectory: true).resolvingSymlinksInPath()
    }
}
