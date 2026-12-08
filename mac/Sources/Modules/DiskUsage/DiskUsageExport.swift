import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct DiskUsageExport: View {
    @ObservedObject var results: ScanResultsStore
    var reportLeftovers: LeftoversModel?

    var body: some View {
        if let reportLeftovers {
            Menu {
                buttons
                    .disabled(results.root == nil)
                Divider()
                ScanReportExport(results: results, leftovers: reportLeftovers)
            } label: {
                Label("Export", systemImage: "square.and.arrow.up")
            }
            .menuStyle(.borderlessButton)
            .fixedSize()
            .forestControl()
            .disabled(results.root == nil && results.summary == nil)
        } else {
            buttons.disabled(results.root == nil)
        }
    }

    private var buttons: some View {
        Group {
            Button("Export CSV…") { save(as: .commaSeparatedText) }
            Button("Export JSON…") { save(as: .json) }
        }
    }

    private func save(as type: UTType) {
        guard let root = results.root else { return }
        let panel = NSSavePanel()
        panel.allowedContentTypes = [type]
        panel.nameFieldStringValue = "ForestRoute Scan.\(type.preferredFilenameExtension ?? "")"
        panel.canCreateDirectories = true
        panel.begin { response in
            guard response == .OK, let url = panel.url else { return }
            Task {
                do {
                    try await Task.detached(priority: .userInitiated) {
                        let data = type == .json ? try ScanExport.json(root) : Data(ScanExport.csv(root).utf8)
                        try data.write(to: url, options: .atomic)
                    }.value
                } catch {
                    let alert = NSAlert()
                    alert.messageText = "Couldn’t Export Scan"
                    alert.informativeText = error.localizedDescription
                    if let window = NSApp.keyWindow {
                        await alert.beginSheetModal(for: window)
                    } else {
                        alert.runModal()
                    }
                }
            }
        }
    }
}
