import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct ScanReportExport: View {
    @ObservedObject var results: ScanResultsStore
    let leftovers: LeftoversModel

    var body: some View {
        Menu {
            Button("HTML…") { save(as: .html) }
            Button("PDF…") { save(as: .pdf) }
        } label: {
            Label("Export Report", systemImage: "doc.text")
        }
        .disabled(results.summary == nil)
    }

    private func save(as type: UTType) {
        guard let scan = results.summary else { return }
        let leftoverResult = leftovers.result
        let version = Bundle.main.object(forInfoDictionaryKey: "FRDisplayVersion") as? String ?? "1.2.026-beta"
        let panel = NSSavePanel()
        panel.allowedContentTypes = [type]
        panel.nameFieldStringValue = "ForestRoute Report.\(type.preferredFilenameExtension ?? "")"
        panel.canCreateDirectories = true
        panel.begin { response in
            guard response == .OK, let url = panel.url else { return }
            Task {
                do {
                    try await Task.detached(priority: .userInitiated) {
                        let comparison = try ScanReport.compare(scan, using: .standard)
                        let report = try ScanReport(scan: scan, version: version,
                                                    leftovers: leftoverResult, comparison: comparison)
                        let html = ScanReportHTML.render(report)
                        if type == .html {
                            try Data(html.utf8).write(to: url, options: .atomic)
                        } else {
                            try ScanReportPDF.write(html, to: url)
                        }
                    }.value
                } catch {
                    let alert = NSAlert(error: error)
                    alert.messageText = "Couldn’t Export Report"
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
