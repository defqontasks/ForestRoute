import AppKit
import SwiftUI

struct QuickCleanupsView: View {
    @ObservedObject var model: QuickCleanupsModel
    @State private var confirmationSheet = TrashConfirmationSheet()

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 10) {
                Spacer(minLength: 0)
                Button {
                    model.startOrStopScan()
                } label: {
                    Label(model.isScanning ? "Stop" : model.result == nil ? "Scan" : "Refresh",
                          systemImage: model.isScanning ? "stop.fill" : "arrow.clockwise")
                }
                .buttonStyle(ForestActionStyle(prominent: !model.isScanning))
                .disabled(model.isMoving)
                Button("Clean…", action: requestTrash)
                    .buttonStyle(ForestActionStyle())
                    .disabled(model.selection.isEmpty || model.isScanning || model.isMoving)
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 12)
            FullDiskAccessBanner(permissionDenied: model.result?.issues.contains(where: \.permissionDenied) == true)
                .padding(.horizontal, 14)
            if model.isScanning || model.isMoving {
                ProgressView(model.isMoving ? "Moving selected items to Trash…" : "Checking cleanup locations…")
                    .padding(10)
            }
            if let result = model.result {
                preview(result)
            } else if !model.isScanning {
                ContentUnavailableView("Scan for Cleanup Candidates", systemImage: "sparkles")
            } else {
                Spacer()
            }
        }
        .forestModuleCard()
        .task {
            if model.result == nil && !model.isScanning && !model.isMoving { model.startOrStopScan() }
        }
        .alert("Quick Cleanups", isPresented: Binding(
            get: { model.errorMessage != nil },
            set: { if !$0 { model.errorMessage = nil } }
        )) {
            Button("OK") { model.errorMessage = nil }
        } message: {
            Text(model.errorMessage ?? "")
        }
    }

    private func preview(_ result: QuickCleanupScan) -> some View {
        let selected = model.selectedItems
        return List {
            Section {
                LabeledContent("Estimated reclaimable", value: size(
                    result.reclaimableBytes, incomplete: result.candidates.contains(where: \.sizeIsIncomplete)
                ))
                LabeledContent("\(selected.count) selected", value: size(
                    selected.reduce(0) { $0 + $1.bytes }, incomplete: selected.contains(where: \.sizeIsIncomplete)
                ))
                if !result.issues.isEmpty {
                    DisclosureGroup("Some locations could not be read") {
                        ForEach(result.issues.sorted { ($0.path, $0.message) < ($1.path, $1.message) }, id: \.self) { issue in
                            Text("\(issue.path) — \(issue.message)")
                                .font(.caption)
                                .textSelection(.enabled)
                        }
                    }
                }
            }

            if result.candidates.isEmpty {
                Text("No cleanup candidates found.").foregroundStyle(.secondary)
            }
            ForEach(QuickCleanupKind.allCases) { kind in
                let items = result.candidates.filter { $0.kind == kind }
                if !items.isEmpty {
                    Section(kind.rawValue) {
                        ForEach(items) { item in row(item) }
                    }
                }
            }

            Section("Home Trash") {
                LabeledContent("Size on disk", value: result.trashBytes.map {
                    size($0, incomplete: result.trashSizeIsIncomplete)
                } ?? "Unavailable")
                Button("Open Trash in Finder") {
                    if !NSWorkspace.shared.open(model.trashURL) {
                        model.errorMessage = "Open Trash from the Dock, then choose Finder > Empty Trash."
                    }
                }
                Text("To empty Trash, choose Finder > Empty Trash.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
        }
        .listStyle(.inset)
    }

    private func row(_ item: QuickCleanupCandidate) -> some View {
        HStack {
            Toggle(isOn: Binding(
                get: { model.selection.contains(item.id) },
                set: { selected in
                    if selected { model.selection.insert(item.id) } else { model.selection.remove(item.id) }
                }
            )) {
                VStack(alignment: .leading) {
                    Text(item.name).lineLimit(1)
                    if let date = item.date {
                        Text(date, format: .dateTime.year().month().day())
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                }
            }
            .toggleStyle(.checkbox)
            .disabled(model.isScanning || model.isMoving)
            .help(item.url.path)
            Spacer()
            Text(item.risk.level.title)
                .font(.caption)
                .help(item.risk.reason)
            Text(size(item.bytes, incomplete: item.sizeIsIncomplete))
                .monospacedDigit()
                .frame(minWidth: 85, alignment: .trailing)
        }
    }

    private func size(_ bytes: Int64, incomplete: Bool) -> String {
        (incomplete ? "≥ " : "") + ByteFormatting.string(for: bytes)
    }

    private func requestTrash() {
        let items = model.selectedItems
        guard let snapshot = model.snapshotID, let window = NSApp.keyWindow,
              let risk = items.map(\.risk).max(by: { $0.level < $1.level }) else { return }
        let bytes = size(items.reduce(0) { $0 + $1.bytes }, incomplete: items.contains(where: \.sizeIsIncomplete))
        let detail = "\(items.count) \(items.count == 1 ? "item" : "items") · \(bytes) on disk"
        confirmationSheet.present(risk: risk, details: detail, in: window) { confirmation in
            model.moveToTrash(items, snapshot: snapshot, confirmation: confirmation)
        }
    }
}
