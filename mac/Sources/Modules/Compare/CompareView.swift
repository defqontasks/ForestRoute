import SwiftUI

struct CompareView: View {
    @ObservedObject var results: ScanResultsStore

    @State private var history: History?
    @State private var baselineID: UUID?
    @State private var comparison: Comparison?

    private struct History {
        let scanID: UUID
        let snapshots: [ScanSnapshot]
    }

    private struct Request: Equatable {
        let scanID: UUID
        let baselineID: UUID
    }

    private struct Comparison {
        let request: Request
        let diff: ScanDiff?
        let skipped: Bool
    }

    var body: some View {
        let summary = results.completedScan
        let snapshots = history?.scanID == summary?.id ? history?.snapshots : nil
        let request = summary.flatMap { scan in
            snapshots.flatMap { choices in
                choices.first { $0.id == baselineID }.map { Request(scanID: scan.id, baselineID: $0.id) }
            }
        }

        Group {
            if let summary, let snapshot = summary.snapshot {
                if let snapshots {
                    if snapshots.isEmpty {
                        ContentUnavailableView(
                            "No Earlier Scan", systemImage: "clock",
                            description: Text("Scan this folder again with the same exclusions to compare changes.")
                        )
                    } else {
                        VStack(alignment: .leading, spacing: 12) {
                            HStack {
                                Text(summary.root.url.path).lineLimit(1).truncationMode(.middle)
                                    .help(summary.root.url.path)
                                Spacer()
                                Picker("Compare against", selection: $baselineID) {
                                    ForEach(snapshots) { baseline in
                                        let date = baseline.date.formatted(date: .abbreviated, time: .standard)
                                        let label = baseline.id == snapshots.first?.id ? "Previous · \(date)" : "Older · \(date)"
                                        Text(label).tag(Optional(baseline.id))
                                    }
                                }
                                .fixedSize()
                            }
                            Text("Current scan: \(snapshot.date.formatted(date: .abbreviated, time: .standard))")
                                .foregroundStyle(.secondary)
                            if let comparison, comparison.request == request {
                                if let diff = comparison.diff {
                                    details(diff, skipped: comparison.skipped)
                                } else {
                                    ContentUnavailableView(
                                        "Snapshot Unavailable", systemImage: "clock.badge.exclamationmark",
                                        description: Text("Choose another snapshot or scan the folder again.")
                                    )
                                }
                            } else {
                                loading("Comparing scans…")
                            }
                        }
                        .padding()
                    }
                } else {
                    loading("Loading scan history…")
                }
            } else {
                ContentUnavailableView(
                    "No Scan Results", systemImage: "arrow.left.arrow.right",
                    description: Text("Start a scan in Disk Usage to build scan history.")
                )
            }
        }
        .forestModuleCard()
        .task(id: summary?.id) {
            guard let summary, let snapshot = summary.snapshot else { return }
            let root = summary.root.url
            guard let snapshots = try? await inBackground({
                try ScanCache.standard.history(root: root, before: snapshot)
            }), !Task.isCancelled else { return }
            baselineID = snapshots.first?.id
            history = History(scanID: summary.id, snapshots: snapshots)
        }
        .task(id: request) {
            guard let summary, let snapshot = summary.snapshot, let request else { return }
            let result = try? await inBackground {
                guard let previous = try ScanCache.standard.load(
                    root: summary.root.url, exclusions: snapshot.exclusions, snapshotID: request.baselineID
                )?.summary else {
                    return Comparison(request: request, diff: nil, skipped: false)
                }
                let diff = try ScanDiff.compare(before: previous.root, after: summary.root)
                return Comparison(request: request, diff: diff, skipped: previous.skippedCount > 0 || summary.skippedCount > 0)
            }
            guard !Task.isCancelled else { return }
            comparison = result
        }
    }

    private func details(_ diff: ScanDiff, skipped: Bool) -> some View {
        let minimum = ByteFormatting.string(for: ScanDiff.largeFileMinimum)
        return VStack(alignment: .leading, spacing: 8) {
            Text("Allocated space: \(ByteFormatting.string(for: diff.before)) → \(ByteFormatting.string(for: diff.after)) (\(signedSize(diff.delta)))")
                .monospacedDigit()
            Text("Files added: \(diff.addedFileCount) · Files removed: \(diff.removedFileCount)")
                .foregroundStyle(.secondary)
            if skipped {
                Label("Some folders could not be read in one or both scans.", systemImage: "exclamationmark.triangle")
                    .foregroundStyle(.secondary)
            }
            TabView {
                Group {
                    if diff.folders.isEmpty {
                        ContentUnavailableView("No Folder Changes", systemImage: "folder")
                    } else {
                        Table(diff.folders) {
                            TableColumn("Folder") { pathLabel($0.path) }
                                .width(min: 150, ideal: 400)
                            TableColumn("Change") { Text($0.kind.rawValue) }
                                .width(min: 70, ideal: 90)
                            TableColumn("Size Change") { Text(signedSize($0.delta)).monospacedDigit() }
                                .width(min: 90, ideal: 110)
                        }
                    }
                }
                .tabItem { Text("Folder Changes") }

                Group {
                    if diff.newLargeFiles.isEmpty {
                        ContentUnavailableView("No New Files of \(minimum) or More", systemImage: "doc")
                    } else {
                        Table(diff.newLargeFiles) {
                            TableColumn("File") { pathLabel($0.path) }
                                .width(min: 150, ideal: 400)
                            TableColumn("Allocated Size") { Text(ByteFormatting.string(for: $0.size)).monospacedDigit() }
                                .width(min: 100, ideal: 120)
                        }
                    }
                }
                .tabItem { Text("New Files ≥ \(minimum)") }
            }
        }
    }

    private func pathLabel(_ path: String) -> some View {
        Text(path).lineLimit(1).truncationMode(.middle).help(path)
    }

    private func signedSize(_ value: Int64) -> String {
        (value > 0 ? "+" : "") + ByteFormatting.string(for: value)
    }

    private func loading(_ title: String) -> some View {
        ProgressView(title).frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private nonisolated func inBackground<Value: Sendable>(
        _ operation: @escaping @Sendable () throws -> Value
    ) async throws -> Value {
        let worker = Task.detached(priority: .userInitiated, operation: operation)
        return try await withTaskCancellationHandler {
            try await worker.value
        } onCancel: {
            worker.cancel()
        }
    }
}
