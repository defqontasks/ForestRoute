import AppKit
import SwiftUI

struct VisualMapView: View {
    @ObservedObject var context: AppContext
    @ObservedObject var results: ScanResultsStore

    @State private var mode = VisualMapMode.treemap
    @State private var colouring = VisualMapColouring.category
    @State private var path: [UUID] = []
    @State private var snapshot: Snapshot?
    @State private var confirmationSheet = TrashConfirmationSheet()
    @State private var errorMessage: String?

    private struct Request: Equatable {
        let scanID: UUID
        let path: [UUID]
        let mode: VisualMapMode
        let size: CGSize
    }

    private struct Snapshot {
        let request: Request
        let layout: VisualMapLayout
    }

    var body: some View {
        Group {
            if let summary = results.summary {
                VStack(spacing: 10) {
                    let folders = snapshot?.request.scanID == summary.id ? snapshot?.layout.folders : nil
                    controls(folders: folders ?? [summary.root], usesLogicalSize: summary.root.allocatedSize == 0)
                    GeometryReader { geometry in
                        map(summary, size: geometry.size)
                    }
                    MapLegend(colouring: colouring)
                }
                .padding(12)
            } else if context.isScanning {
                ContentUnavailableView("Scanning…", systemImage: "magnifyingglass")
            } else {
                ContentUnavailableView("No Scan Results", systemImage: "square.grid.3x3.fill",
                                       description: Text("Start a scan in Disk Usage to see its visual map."))
            }
        }
        .forestModuleCard()
        .alert("Move to Trash", isPresented: Binding(
            get: { errorMessage != nil }, set: { if !$0 { errorMessage = nil } }
        )) {
            Button("OK") { errorMessage = nil }
        } message: {
            Text(errorMessage ?? "")
        }
    }

    private func controls(folders: [DiskNode], usesLogicalSize: Bool) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                ForestSegmentedControl("Layout", selection: $mode, options: VisualMapMode.allCases, title: \.rawValue)

                Spacer()

                Picker("Colour by", selection: $colouring) {
                    Text("File Category").tag(VisualMapColouring.category)
                    Text("Depth").tag(VisualMapColouring.depth)
                }
                .fixedSize()
            }

            HStack {
                Button {
                    path = folders.dropLast().map(\.id)
                } label: {
                    Label("Back", systemImage: "chevron.left").labelStyle(.iconOnly)
                }
                .disabled(folders.count <= 1)
                .help("Zoom out one folder")

                ScrollView(.horizontal) {
                    HStack(spacing: 6) {
                        ForEach(Array(folders.enumerated()), id: \.element.id) { index, folder in
                            if index > 0 {
                                Image(systemName: "chevron.right")
                                    .font(.caption2)
                                    .foregroundStyle(.secondary)
                                    .accessibilityHidden(true)
                            }
                            let name = folder.name.isEmpty ? folder.url.path : folder.name
                            if index == folders.count - 1 {
                                Text(name).fontWeight(.semibold)
                            } else {
                                Button(name) { path = folders.prefix(index + 1).map(\.id) }
                                    .buttonStyle(.link)
                            }
                        }
                    }
                    .fixedSize()
                }
                .defaultScrollAnchor(.trailing)

                Text(usesLogicalSize ? "Logical Size" : "Size on Disk")
                    .foregroundStyle(.secondary)
                    .font(.caption)
            }
        }
    }

    private func map(_ summary: ScanSummary, size: CGSize) -> some View {
        let request = Request(scanID: summary.id, path: path, mode: mode, size: size)
        return Group {
            if let snapshot, snapshot.request == request {
                if snapshot.layout.regions.isEmpty {
                    ContentUnavailableView("No Items to Map", systemImage: "square.grid.3x3.fill")
                } else {
                    VisualMapCanvas(layout: snapshot.layout, colouring: colouring, isScanning: context.isScanning) {
                        path = $0
                    } onTrash: { item, window in
                        requestTrash(item, scanID: summary.id, in: window)
                    }
                    .id(request.mode)
                }
            } else {
                ProgressView("Building map…")
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .task(id: request) {
            await build(request, root: summary.root)
        }
    }

    private func build(_ request: Request, root: DiskNode) async {
        let worker = Task.detached(priority: .userInitiated) {
            try VisualMapLayout.build(root: root, path: request.path, mode: request.mode, size: request.size)
        }
        let layout = try? await withTaskCancellationHandler {
            try await worker.value
        } onCancel: {
            worker.cancel()
        }
        guard !Task.isCancelled, let layout else { return }
        snapshot = Snapshot(request: request, layout: layout)
    }

    private func requestTrash(_ item: VisualMapLayout.Item, scanID: UUID, in window: NSWindow) {
        guard !context.isScanning, results.summary?.id == scanID, let node = item.node else { return }
        let risk = LocalDeleteRisk.current(for: node)
        let path = node.url.path
        let details = "\(node.isDirectory ? "Entire folder: " : "")\(path)\n"
            + "\(ByteFormatting.string(for: node.allocatedSize)) on disk"
        confirmationSheet.present(risk: risk, details: details, in: window) { confirmation in
            do {
                guard results.summary?.id == scanID else { throw CocoaError(.fileNoSuchFile) }
                try context.moveToTrash(at: item.path, confirmation: confirmation)
            } catch {
                errorMessage = error.localizedDescription
            }
        }
    }
}
