import AppKit
import SwiftUI

struct DiskUsageScanToolbar: View {
    @ObservedObject var context: AppContext
    @ObservedObject var results: ScanResultsStore
    @Binding var query: String
    @State private var volumes: [URL] = []

    private let home = FileManager.default.homeDirectoryForCurrentUser

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 10) {
                Menu {
                    Button {
                        context.openRoot(home)
                    } label: {
                        Label("Home", systemImage: "house")
                    }

                    if !volumes.isEmpty {
                        Divider()
                        ForEach(volumes, id: \.self) { volume in
                            Button {
                                context.openRoot(volume)
                            } label: {
                                Label(FileManager.default.displayName(atPath: volume.path), systemImage: "internaldrive")
                            }
                        }
                    }
                } label: {
                    Label(context.selectedRootURL.map { FileManager.default.displayName(atPath: $0.path) } ?? "Locations",
                          systemImage: "internaldrive")
                        .lineLimit(1)
                        .frame(width: 114, alignment: .leading)
                }
                .menuStyle(.borderlessButton)
                .fixedSize()
                .forestControl()
                .disabled(context.isScanning)

                Button(action: chooseFolder) {
                    Label("Choose Folder…", systemImage: "folder")
                        .fixedSize()
                }
                .buttonStyle(ForestActionStyle())
                .disabled(context.isScanning)

                HStack(spacing: 5) {
                    Image(systemName: "magnifyingglass")
                        .foregroundStyle(.secondary)
                        .accessibilityHidden(true)
                    TextField("Search by name…", text: $query)
                        .textFieldStyle(.plain)
                        .onExitCommand { query = "" }
                    if !query.isEmpty {
                        Button {
                            query = ""
                        } label: {
                            Image(systemName: "xmark.circle.fill")
                        }
                        .buttonStyle(.plain)
                        .accessibilityLabel("Clear search")
                    }
                }
                .forestControl()
                .frame(minWidth: 100, maxWidth: .infinity)
                .disabled(results.root == nil || context.isScanning)

                DiskUsageExport(results: results, reportLeftovers: context.leftovers)

                if context.isScanning {
                    Button(action: context.cancelScan) {
                        Label("Stop", systemImage: "stop.fill")
                    }
                    .buttonStyle(ForestActionStyle())
                } else {
                    Button {
                        Task { _ = try? await context.scanSelectedRoot() }
                    } label: {
                        Label("Scan", systemImage: "play")
                    }
                    .buttonStyle(ForestActionStyle(prominent: true))
                    .disabled(context.selectedRootURL == nil)
                }
            }

            if context.isRefreshingCached {
                Label("Cached, refreshing…", systemImage: "arrow.clockwise")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            } else if context.isScanning {
                DiskUsageScanProgressView(store: context.scanProgressStore, rootURL: context.selectedRootURL)
            }
        }
        .onAppear(perform: refreshVolumes)
        .onReceive(NSWorkspace.shared.notificationCenter.publisher(for: NSWorkspace.didMountNotification)) { _ in
            refreshVolumes()
        }
        .onReceive(NSWorkspace.shared.notificationCenter.publisher(for: NSWorkspace.didUnmountNotification)) { _ in
            refreshVolumes()
        }
    }

    private func refreshVolumes() {
        let keys: Set<URLResourceKey> = [.volumeIsLocalKey]
        volumes = FileManager.default.mountedVolumeURLs(
            includingResourceValuesForKeys: Array(keys),
            options: .skipHiddenVolumes
        )?.filter { (try? $0.resourceValues(forKeys: keys).volumeIsLocal) == true } ?? []
    }

    private func chooseFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = false
        panel.directoryURL = context.selectedRootURL
        panel.prompt = "Choose"

        if panel.runModal() == .OK, let url = panel.url {
            context.openRoot(url.resolvingSymlinksInPath())
        }
    }
}
