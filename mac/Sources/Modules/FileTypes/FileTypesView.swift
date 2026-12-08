import SwiftUI

struct FileTypesView: View {
    @ObservedObject var context: AppContext
    @ObservedObject var results: ScanResultsStore

    @State private var showsExtensions = false
    @State private var group: FileTypeGroup?
    @State private var fileSelection: UUID?
    @State private var sortOrder = [KeyPathComparator(\FileTypeRow.allocatedSize, order: .reverse)]
    @State private var snapshot: Snapshot?
    @State private var ranking: Ranking?

    private struct Snapshot {
        let scanID: UUID
        let breakdown: FileTypeBreakdown
    }

    private struct Selection: Equatable {
        let scanID: UUID
        let group: FileTypeGroup
    }

    private struct Ranking {
        let selection: Selection
        let files: [LargestFile]
    }

    var body: some View {
        let summary = results.summary
        Group {
            if let summary {
                if let snapshot, snapshot.scanID == summary.id {
                    if snapshot.breakdown.categories.isEmpty {
                        ContentUnavailableView("No Files", systemImage: "chart.pie")
                    } else {
                        breakdownView(snapshot.breakdown, summary: summary)
                    }
                } else {
                    ProgressView("Grouping files…")
                }
            } else if context.isScanning {
                ContentUnavailableView("Scanning…", systemImage: "magnifyingglass")
            } else {
                ContentUnavailableView(
                    "No Scan Results", systemImage: "chart.pie",
                    description: Text("Start a scan in Disk Usage to see file types here.")
                )
            }
        }
        .forestModuleCard()
        .task(id: summary?.id) {
            await aggregate(summary)
        }
    }

    private func breakdownView(_ breakdown: FileTypeBreakdown, summary: ScanSummary) -> some View {
        let rows = showsExtensions ? breakdown.extensions : breakdown.categories
        let selection = group.map { Selection(scanID: summary.id, group: $0) }

        return VStack(spacing: 0) {
            if breakdown.topExtensions.first?.allocatedSize ?? 0 > 0 {
                FileTypeCharts(breakdown: breakdown)
            }
            ForestSegmentedControl("Group by", selection: $showsExtensions, options: [false, true]) {
                $0 ? "Extension" : "Category"
            }
            .padding(8)
            .onChange(of: showsExtensions) { _, _ in group = nil }

            Divider()
            VSplitView {
                groupTable(rows.sorted(using: sortOrder))
                    .frame(minHeight: 85)
                filesView(selection)
                    .frame(minHeight: 100)
            }
        }
        .task(id: selection) {
            await rank(selection, in: summary, breakdown: breakdown)
        }
    }

    @ViewBuilder
    private func groupTable(_ rows: [FileTypeRow]) -> some View {
        if showsExtensions {
            Table(rows, selection: $group, sortOrder: $sortOrder) {
                TableColumn("Extension", value: \.name)
                TableColumn("Category", value: \.categoryName)
                totalColumns
            }
        } else {
            Table(rows, selection: $group, sortOrder: $sortOrder) {
                TableColumn("Category", value: \.name)
                totalColumns
            }
        }
    }

    @TableColumnBuilder<FileTypeRow, KeyPathComparator<FileTypeRow>>
    private var totalColumns: some TableColumnContent<FileTypeRow, KeyPathComparator<FileTypeRow>> {
        TableColumn("File Count", value: \.fileCount) { row in
            Text(row.fileCount, format: .number).monospacedDigit()
        }
        TableColumn("Size on Disk", value: \.allocatedSize) { row in
            Text(ByteFormatting.string(for: row.allocatedSize)).monospacedDigit()
        }
        TableColumn("% of Scan", value: \.fraction) { row in
            Text(row.fraction, format: .percent.precision(.fractionLength(0...2))).monospacedDigit()
        }
    }

    private func filesView(_ selection: Selection?) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            if let selection {
                Text("Largest items in \(selection.group.label)")
                    .font(.headline)
                    .padding(.horizontal, 8)
                    .padding(.top, 4)
                if let ranking, ranking.selection == selection {
                    fileTable(ranking.files, scanID: selection.scanID)
                } else {
                    ProgressView("Ranking files…")
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                }
            } else {
                Text("Select a category or extension to see its largest files.")
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
    }

    private func fileTable(_ files: [LargestFile], scanID: UUID) -> some View {
        Table(files, selection: $fileSelection) {
            TableColumn("Name") { file in
                Text(file.name).lineLimit(1).help(file.name)
            }
            TableColumn("Size on Disk") { file in
                Text(ByteFormatting.string(for: file.allocatedSize)).monospacedDigit()
            }
            .width(min: 70, ideal: 90)
            TableColumn("Path") { file in
                Text(file.path).lineLimit(1).truncationMode(.middle).help(file.path)
            }
        }
        .modifier(ScanFileActions(files: files, scanID: scanID, context: context))
    }

    private func aggregate(_ summary: ScanSummary?) async {
        guard !Task.isCancelled else { return }
        snapshot = nil
        guard let summary else {
            group = nil
            return
        }

        let worker = Task.detached(priority: .userInitiated) {
            try FileTypeBreakdown.aggregate(summary.root)
        }
        let breakdown = try? await withTaskCancellationHandler {
            try await worker.value
        } onCancel: {
            worker.cancel()
        }
        guard !Task.isCancelled, let breakdown else { return }
        let rows = showsExtensions ? breakdown.extensions : breakdown.categories
        if let group, !rows.contains(where: { $0.id == group }) {
            self.group = nil
        }
        snapshot = Snapshot(scanID: summary.id, breakdown: breakdown)
    }

    private func rank(_ selection: Selection?, in summary: ScanSummary, breakdown: FileTypeBreakdown) async {
        guard !Task.isCancelled else { return }
        fileSelection = nil
        ranking = nil
        guard let selection else { return }

        let worker = Task.detached(priority: .userInitiated) {
            try breakdown.largest(in: summary.root, matching: selection.group, limit: 100,
                                  riskContext: LocalDeleteRisk.context)
        }
        let files = try? await withTaskCancellationHandler {
            try await worker.value
        } onCancel: {
            worker.cancel()
        }
        guard !Task.isCancelled, let files else { return }
        ranking = Ranking(selection: selection, files: files)
    }
}
