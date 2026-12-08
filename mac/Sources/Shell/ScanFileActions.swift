import AppKit
import SwiftUI

protocol ScanFileActionItem: Identifiable where ID == UUID {
    var node: DiskNode { get }
    var nodePath: [UUID] { get }
    var url: URL { get }
    func validateForTrash(_ current: DiskNode) throws
}

extension LargestFile: ScanFileActionItem {
    func validateForTrash(_ current: DiskNode) throws {}
}

extension OldFile: ScanFileActionItem {}

struct ScanFileActions<File: ScanFileActionItem>: ViewModifier {
    let files: [File]
    let scanID: UUID?
    let context: AppContext

    @State private var confirmationSheet = TrashConfirmationSheet()
    @State private var errorMessage: String?

    func body(content: Content) -> some View {
        content
            .contextMenu(forSelectionType: UUID.self) { ids in
                if ids.count == 1, let file = files.first(where: { ids.contains($0.id) }) {
                    Button("Reveal in Finder") {
                        NSWorkspace.shared.activateFileViewerSelecting([file.url])
                    }
                    Button("Copy Path") {
                        NSPasteboard.general.clearContents()
                        NSPasteboard.general.setString(file.url.path, forType: .string)
                    }
                    Divider()
                    Button(file.node.isDirectory ? "Move Bundle to Trash…" : "Move to Trash…") {
                        requestTrash(file)
                    }
                    .disabled(context.isScanning)
                }
            }
            .alert("Move to Trash", isPresented: Binding(
                get: { errorMessage != nil },
                set: { if !$0 { errorMessage = nil } }
            )) {
                Button("OK") { errorMessage = nil }
            } message: {
                Text(errorMessage ?? "")
            }
    }

    private func requestTrash(_ file: File) {
        guard !context.isScanning, context.scanResults.summary?.id == scanID,
              let window = NSApp.keyWindow else { return }
        let risk = LocalDeleteRisk.current(for: file.node)
        let item = file.node.isDirectory ? "Entire bundle: \(file.url.path)" : file.url.path
        let details = "\(item)\n\(ByteFormatting.string(for: file.node.allocatedSize)) on disk"
        confirmationSheet.present(risk: risk, details: details, in: window) { confirmation in
            do {
                guard context.scanResults.summary?.id == scanID else { throw CocoaError(.fileNoSuchFile) }
                try context.moveToTrash(
                    at: file.nodePath, confirmation: confirmation, validate: file.validateForTrash
                )
            } catch {
                errorMessage = error.localizedDescription
            }
        }
    }
}
