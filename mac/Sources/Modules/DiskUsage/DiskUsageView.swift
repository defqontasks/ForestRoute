import SwiftUI

struct DiskUsageView: View {
    @ObservedObject var context: AppContext
    @ObservedObject var results: ScanResultsStore
    @State private var sizeMode: DiskUsageSizeMode = .logical
    @State private var focusPath: [UUID] = []
    @State private var selectedPath: [UUID] = []
    @State private var selectionRequest: UUID?
    @State private var query = ""
    @State private var searchResult: SearchResult?

    private struct Search: Equatable {
        let snapshotID: UUID
        let folderID: UUID
        let query: String
    }

    private struct SearchResult {
        let search: Search
        let id = UUID()
        let root: DiskNode?
    }

    var body: some View {
        let summary = context.isScanning ? results.preview : results.summary
        let skipped = summary?.skippedCount ?? 0
        VStack(spacing: 12) {
            DiskUsageScanToolbar(context: context, results: results, query: $query)
            DiskUsageSummaryCard(rootURL: context.selectedRootURL, summary: summary, isScanning: context.isScanning)
            FullDiskAccessBanner(
                permissionDenied: results.skippedCount > 0 || (results.preview?.skippedCount ?? 0) > 0,
                checksAccessOnFocus: false,
                skippedCount: skipped
            )
            VStack(spacing: 0) {
                if summary == nil || context.scanError != nil {
                    treeHeader {
                        if let root = context.selectedRootURL {
                            Text(root.path).lineLimit(1).truncationMode(.middle).help(root.path)
                        }
                    }
                    emptyColumnHeaders
                }
                scanContent(summary)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
            .forestCard()
        }
    }

    @ViewBuilder private func scanContent(_ summary: ScanSummary?) -> some View {
        if let error = context.scanError {
            ContentUnavailableView("Scan Failed", systemImage: "exclamationmark.triangle", description: Text(error))
        } else if let summary {
            outlineContent(summary, isLive: context.isScanning)
        } else if context.isScanning {
            Spacer()
        } else if context.selectedRootURL != nil {
            ContentUnavailableView {
                Label("Ready to Scan", systemImage: "folder")
            } description: {
                Text("Click Scan to measure disk usage for the selected location.")
            }
        } else {
            ContentUnavailableView {
                Label("Disk Usage", systemImage: "internaldrive")
            } description: {
                Text("Select a volume, Home, or a folder to scan.")
            }
        }
    }

    private func outlineContent(_ summary: ScanSummary, isLive: Bool) -> some View {
        let root = summary.root
        let focusCrumbs = DiskBreadcrumb.folders(in: root, along: focusPath)
        let visiblePath = focusCrumbs.last?.path ?? [root.id]
        let focused = root.node(at: visiblePath.dropFirst()) ?? root
        let crumbs = selectedPath.starts(with: visiblePath)
            ? DiskBreadcrumb.folders(in: root, along: selectedPath)
            : focusCrumbs
        let search = isLive || query.isEmpty ? nil : Search(snapshotID: summary.id, folderID: focused.id, query: query)

        return VStack(spacing: 0) {
            treeHeader {
                DiskUsageBreadcrumbBar(crumbs: crumbs) { crumb in
                    query = ""
                    focus(on: crumb.path)
                }
            }

            let projection = search.flatMap { search in searchResult.flatMap { $0.search == search ? $0 : nil } }
            if let displayRoot = search == nil ? focused : projection?.root {
                DiskUsageOutline(
                    root: displayRoot, snapshotID: summary.id, projectionID: projection?.id,
                    isLive: isLive, sizeMode: sizeMode, selectionRequest: selectionRequest
                ) { path in
                    focus(on: visiblePath.dropLast() + path)
                } onSelect: { path in
                    selectedPath = path.map { visiblePath.dropLast() + $0 } ?? visiblePath
                } onTrash: { path, confirmation in
                    try context.moveToTrash(at: visiblePath.dropLast() + path, confirmation: confirmation)
                }
            } else if projection != nil {
                ContentUnavailableView.search(text: query)
            } else {
                ProgressView("Searching…")
                    .frame(maxHeight: .infinity)
            }
        }
        .task(id: search) {
            searchResult = nil
            guard let search else { return }
            do {
                try await Task.sleep(for: .milliseconds(200))
                let worker = Task.detached(priority: .userInitiated) { try focused.matchingTree(search.query) }
                let filtered = try await withTaskCancellationHandler {
                    try await worker.value
                } onCancel: {
                    worker.cancel()
                }
                try Task.checkCancellation()
                searchResult = SearchResult(search: search, root: filtered)
            } catch {
                // The query, focus, or scan changed.
            }
        }
    }

    private func treeHeader<Content: View>(@ViewBuilder content: () -> Content) -> some View {
        HStack(spacing: 10) {
            content()
                .font(ForestTheme.caption)
                .foregroundStyle(ForestTheme.muted)
                .frame(maxWidth: .infinity, alignment: .leading)
            ForestSegmentedControl("Size display", selection: $sizeMode, options: DiskUsageSizeMode.allCases,
                                   title: \.rawValue)
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 7)
    }

    private var emptyColumnHeaders: some View {
        HStack(spacing: 3) {
            ForEach(DiskUsageOutlineColumn.allCases, id: \.self) { column in
                Text(column == .alternateSize ? sizeMode.alternate.rawValue : column.rawValue)
                    .lineLimit(1)
                    .frame(
                        minWidth: column == .name ? 85 : nil,
                        maxWidth: column == .name ? .infinity : column.width,
                        alignment: .leading
                    )
            }
        }
        .font(ForestTheme.caption)
        .padding(.horizontal, 12)
        .padding(.vertical, 7)
        .background(ForestTheme.surfaceEnd)
        .overlay(alignment: .bottom) { Rectangle().fill(ForestTheme.border).frame(height: 1) }
        .accessibilityElement(children: .contain)
    }

    private func focus(on path: [UUID]) {
        focusPath = path
        selectedPath = path
        selectionRequest = UUID()
    }
}
