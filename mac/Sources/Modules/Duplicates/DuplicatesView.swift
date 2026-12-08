import AppKit
import SwiftUI

struct DuplicatesView: View {
    @ObservedObject var context: AppContext
    @ObservedObject var scanResults: ScanResultsStore
    @ObservedObject var model: DuplicatesModel
    @State private var confirmationSheet = TrashConfirmationSheet()

    private var canSearch: Bool { !context.isScanning && scanResults.root != nil }
    private var canTrash: Bool { canSearch && model.progress == nil && !model.selectedExtras.isEmpty }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 10) {
                Spacer(minLength: 0)
                Button {
                    if model.progress != nil { model.stop() }
                    else if let root = scanResults.root { model.start(in: root) }
                } label: {
                    if model.progress != nil { Label("Stop", systemImage: "stop.fill") }
                    else { Label("Find Duplicates", systemImage: "magnifyingglass") }
                }
                .buttonStyle(ForestActionStyle(prominent: model.progress == nil))
                .disabled(model.progress == nil && (!canSearch || !(0...Int(Int64.max / 1_000_000)).contains(model.minimumMB)))
                Button(action: confirmTrash) { Label("Move Selected Extras to Trash", systemImage: "trash") }
                    .buttonStyle(ForestActionStyle())
                    .disabled(!canTrash)
            }
            .padding(.horizontal, 14)
            .padding(.top, 12)
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    Text("Minimum file size")
                    TextField("Minimum file size", value: $model.minimumMB, format: .number)
                        .labelsHidden()
                        .frame(width: 64)
                    Text("MB")
                    Spacer()
                    Toggle("Include package contents", isOn: $model.includesPackageContents)
                }
                .disabled(model.progress != nil)
                if let progress = model.progress { progressView(progress) }
            }
            .padding()
            Divider()
            if let groups = model.groups, !groups.isEmpty {
                List(groups) { group in
                    DisclosureGroup {
                        ForEach(group.files) { file in fileRow(file, group: group) }
                    } label: {
                        HStack {
                            Text("\(group.files.count) copies")
                            Spacer()
                            Text("\(ByteFormatting.string(for: group.wastedBytes)) wasted")
                                .monospacedDigit()
                                .foregroundStyle(.secondary)
                        }
                    }
                }
                .listStyle(.inset)
            } else if model.progress == nil {
                ContentUnavailableView(
                    model.groups != nil ? "No Duplicates Found" : canSearch ? "Find Duplicates" : "Scan a Folder First",
                    systemImage: "doc.on.doc"
                )
            } else {
                Spacer()
            }
        }
        .forestModuleCard()
        .alert("Duplicates", isPresented: Binding(
            get: { model.errorMessage != nil },
            set: { if !$0 { model.errorMessage = nil } }
        )) {
            Button("OK") { model.errorMessage = nil }
        } message: {
            Text(model.errorMessage ?? "")
        }
    }

    @ViewBuilder private func progressView(_ progress: DuplicateFinder.Progress) -> some View {
        switch progress {
        case .collecting:
            ProgressView("Collecting files by size…")
        case let .samples(completed, total):
            hashProgress("Comparing file samples", completed, total)
        case let .contents(completed, total):
            hashProgress("Verifying file contents", completed, total)
        }
    }

    private func hashProgress(_ title: String, _ completed: Int, _ total: Int) -> some View {
        ProgressView(value: Double(completed), total: Double(max(1, total))) {
            Text("\(title) · \(completed) of \(total)")
        }
    }

    private func fileRow(_ file: DuplicateFile, group: DuplicateGroup) -> some View {
        let isKept = group.keeper.id == file.id
        return HStack {
            Toggle(isOn: Binding(
                get: { group.selected.contains(file.id) },
                set: { model.select(file, in: group.id, $0) }
            )) {
                Text("Select for Trash")
            }
            .labelsHidden()
            .toggleStyle(.checkbox)
            .disabled(isKept || model.progress != nil)

            Text(file.url.path)
                .lineLimit(1)
                .truncationMode(.middle)
                .help(file.url.path)
            Spacer(minLength: 0)
            if isKept {
                Label("Kept", systemImage: "checkmark.shield").foregroundStyle(.secondary)
            } else {
                Button("Keep This Copy") { model.keep(file, in: group.id) }
                    .disabled(model.progress != nil)
            }
            Button {
                NSWorkspace.shared.activateFileViewerSelecting([file.url])
            } label: {
                Label("Reveal in Finder", systemImage: "folder")
            }
            .labelStyle(.iconOnly)
            .help("Reveal in Finder")
            Button {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(file.url.path, forType: .string)
            } label: {
                Label("Copy Path", systemImage: "doc.on.clipboard")
            }
            .labelStyle(.iconOnly)
            .help("Copy Path")
        }
        .buttonStyle(.borderless)
    }

    private func confirmTrash() {
        let extras = model.selectedExtras
        guard canTrash, let window = NSApp.keyWindow,
              let risk = extras.map({ LocalDeleteRisk.current(for: $0.url, isDirectory: false) })
                .max(by: { $0.level < $1.level }) else { return }
        let snapshot = model.snapshotID
        let paths = extras.prefix(5).map { $0.url.path }.joined(separator: "\n")
        let remaining = extras.count > 5 ? "\n… and \(extras.count - 5) more" : ""
        confirmationSheet.present(
            risk: risk, details: "\(extras.count) selected extras\n\n\(paths)\(remaining)", in: window
        ) { confirmation in
            model.moveSelectedToTrash(snapshot: snapshot, confirmation: confirmation, context: context)
        }
    }
}
