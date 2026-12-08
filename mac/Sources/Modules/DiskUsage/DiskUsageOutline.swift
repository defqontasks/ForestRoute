import AppKit
import SwiftUI

struct DiskUsageOutline: NSViewRepresentable {
    let root: DiskNode
    let snapshotID: UUID
    let projectionID: UUID?
    let isLive: Bool
    let sizeMode: DiskUsageSizeMode
    let selectionRequest: UUID?
    let onFocus: ([UUID]) -> Void
    let onSelect: ([UUID]?) -> Void
    let onTrash: ([UUID], TrashConfirmation) throws -> Void

    func makeCoordinator() -> Coordinator {
        Coordinator(root: root, snapshotID: snapshotID, projectionID: projectionID, sizeMode: sizeMode)
    }

    func makeNSView(context: Context) -> NSScrollView {
        context.coordinator.makeScrollView()
    }

    func updateNSView(_ scrollView: NSScrollView, context: Context) {
        guard let outline = scrollView.documentView as? DiskUsageOutlineView else { return }
        outline.onFocus = onFocus
        outline.onTrash = isLive ? nil : onTrash
        context.coordinator.onSelect = onSelect
        context.coordinator.update(root: root, snapshotID: snapshotID, projectionID: projectionID,
                                   isLive: isLive, sizeMode: sizeMode, selectionRequest: selectionRequest, in: outline)
    }

    @MainActor
    final class Coordinator: NSObject, NSOutlineViewDataSource, NSOutlineViewDelegate {
        private var rootItem: DiskUsageOutlineItem
        private var snapshotID: UUID
        private var projectionID: UUID?
        private var sizeMode: DiskUsageSizeMode
        private var selectionRequest: UUID?
        private var isReloading = false
        var onSelect: (([UUID]?) -> Void)?
        private var sortColumn: DiskUsageOutlineColumn = .size
        private var ascending = false
        private var orderVersion = 0

        init(root: DiskNode, snapshotID: UUID, projectionID: UUID?, sizeMode: DiskUsageSizeMode) {
            rootItem = DiskUsageOutlineItem(node: root)
            self.snapshotID = snapshotID
            self.projectionID = projectionID
            self.sizeMode = sizeMode
        }

        func makeScrollView() -> NSScrollView {
            let outline = DiskUsageOutlineView()
            outline.style = .plain
            outline.rowHeight = 24
            outline.backgroundColor = NSColor(ForestTheme.row)
            outline.stronglyReferencesItems = true
            outline.allowsColumnReordering = false
            outline.columnAutoresizingStyle = .firstColumnOnlyAutoresizingStyle
            outline.setAccessibilityLabel("Disk usage outline")

            for kind in DiskUsageOutlineColumn.allCases {
                let column = kind.makeColumn()
                outline.addTableColumn(column)
                if kind == .name { outline.outlineTableColumn = column }
            }
            outline.sortDescriptors = [NSSortDescriptor(key: sortColumn.rawValue, ascending: ascending)]
            updateColumnTitle(in: outline)

            let scrollView = NSScrollView()
            scrollView.hasVerticalScroller = true
            scrollView.hasHorizontalScroller = true
            scrollView.autohidesScrollers = true
            scrollView.drawsBackground = false
            scrollView.documentView = outline

            outline.delegate = self
            outline.dataSource = self
            outline.reloadData()
            expandRoot(in: outline)
            return scrollView
        }

        func update(root: DiskNode, snapshotID: UUID, projectionID: UUID?, isLive: Bool, sizeMode: DiskUsageSizeMode,
                    selectionRequest: UUID?, in outline: NSOutlineView) {
            let rootChanged = root.id != rootItem.node.id || projectionID != self.projectionID
            let sizeModeChanged = sizeMode != self.sizeMode
            if rootChanged || snapshotID != self.snapshotID || sizeModeChanged {
                self.snapshotID = snapshotID
                self.projectionID = projectionID
                self.sizeMode = sizeMode
                if rootChanged {
                    rootItem = DiskUsageOutlineItem(node: root)
                } else if isLive && !sizeModeChanged {
                    updateLive(root, in: outline)
                } else {
                    rootItem.updateNode(root)
                }
                if sizeModeChanged { updateColumnTitle(in: outline) }
                if rootChanged || !isLive || sizeModeChanged { reload(outline) }
                if rootChanged { expandRoot(in: outline) }
            }
            guard selectionRequest != self.selectionRequest else { return }
            self.selectionRequest = selectionRequest
            let row = outline.row(forItem: rootItem)
            guard selectionRequest != nil, row >= 0 else { return }
            isReloading = true
            outline.selectRowIndexes(IndexSet(integer: row), byExtendingSelection: false)
            outline.scrollRowToVisible(row)
            isReloading = false
        }

        private func expandRoot(in outline: NSOutlineView) {
            // Reveal small result sets while keeping large result trees bounded by disclosure rows.
            let revealAll = projectionID != nil && fitsExpansionBudget(rootItem.node, remaining: 100) != nil
            outline.expandItem(rootItem, expandChildren: revealAll)
        }

        private func fitsExpansionBudget(_ node: DiskNode, remaining: Int) -> Int? {
            guard remaining > node.children.count else { return nil }
            var remaining = remaining - 1
            for child in node.children {
                guard let unused = fitsExpansionBudget(child, remaining: remaining) else { return nil }
                remaining = unused
            }
            return remaining
        }

        private func updateColumnTitle(in outline: NSOutlineView) {
            outline.tableColumn(withIdentifier: DiskUsageOutlineColumn.alternateSize.identifier)?.title =
                sizeMode.alternate.rawValue
        }

        private func reload(_ outline: NSOutlineView) {
            let selected = selectedItem(in: outline)
            isReloading = true
            orderVersion += 1
            outline.reloadData()
            restoreSelection(selected, in: outline)
            isReloading = false
        }

        private func updateLive(_ root: DiskNode, in outline: NSOutlineView) {
            let selected = selectedItem(in: outline)
            var changed: Set<UUID> = []
            var newlyExpandable: [DiskUsageOutlineItem] = []
            rootItem.updateLiveNode(root) { item, canNowExpand in
                changed.insert(item.node.id)
                if canNowExpand { newlyExpandable.append(item) }
            }
            guard !changed.isEmpty else { return }

            isReloading = true
            for item in newlyExpandable {
                outline.reloadItem(item, reloadChildren: true)
            }
            let columns: [DiskUsageOutlineColumn] = [.size, .alternateSize, .items, .percent]
            let metricColumns = columns.map { ($0, outline.column(withIdentifier: $0.identifier)) }
            outline.enumerateAvailableRowViews { _, row in
                guard row >= 0, let item = outline.item(atRow: row) as? DiskUsageOutlineItem else { return }
                let itemChanged = changed.contains(item.node.id)
                let parentChanged = item.parent.map { changed.contains($0.node.id) } ?? false
                for (column, index) in metricColumns where index >= 0 {
                    guard itemChanged || (column == .percent && parentChanged),
                          let cell = outline.view(atColumn: index, row: row, makeIfNecessary: false)
                            as? DiskUsageOutlineCell else { continue }
                    cell.update(item: item, column: column, sizeMode: sizeMode)
                }
            }
            restoreSelection(selected, in: outline)
            isReloading = false
        }

        private func selectedItem(in outline: NSOutlineView) -> DiskUsageOutlineItem? {
            let row = outline.selectedRow
            return row >= 0 ? outline.item(atRow: row) as? DiskUsageOutlineItem : nil
        }

        private func restoreSelection(_ item: DiskUsageOutlineItem?, in outline: NSOutlineView) {
            guard let item else { return }
            let row = outline.row(forItem: item)
            if row >= 0 && row != outline.selectedRow {
                outline.selectRowIndexes(IndexSet(integer: row), byExtendingSelection: false)
            }
        }

        func outlineViewSelectionDidChange(_ notification: Notification) {
            guard !isReloading, let outline = notification.object as? NSOutlineView else { return }
            onSelect?(selectedItem(in: outline)?.path)
        }

        func outlineView(_ outlineView: NSOutlineView, numberOfChildrenOfItem item: Any?) -> Int {
            (item as? DiskUsageOutlineItem)?.node.children.count ?? 1
        }

        func outlineView(_ outlineView: NSOutlineView, isItemExpandable item: Any) -> Bool {
            guard let item = item as? DiskUsageOutlineItem else { return false }
            return !item.node.children.isEmpty
        }

        func outlineView(_ outlineView: NSOutlineView, child index: Int, ofItem item: Any?) -> Any {
            guard let parent = item as? DiskUsageOutlineItem else { return rootItem }
            return parent.child(at: index, orderVersion: orderVersion) {
                sortColumn.precedes($0, $1, ascending: ascending, sizeMode: sizeMode)
            }
        }

        func outlineView(_ outlineView: NSOutlineView, sortDescriptorsDidChange oldDescriptors: [NSSortDescriptor]) {
            guard let descriptor = outlineView.sortDescriptors.first,
                  let key = descriptor.key,
                  let column = DiskUsageOutlineColumn(rawValue: key) else { return }
            sortColumn = column
            ascending = descriptor.ascending
            reload(outlineView)
        }

        func outlineView(_ outlineView: NSOutlineView, rowViewForItem item: Any) -> NSTableRowView? {
            DiskUsageOutlineRow()
        }

        func outlineView(_ outlineView: NSOutlineView, viewFor tableColumn: NSTableColumn?, item: Any) -> NSView? {
            guard let tableColumn, let item = item as? DiskUsageOutlineItem,
                  let column = DiskUsageOutlineColumn(rawValue: tableColumn.identifier.rawValue) else { return nil }

            let cell = outlineView.makeView(withIdentifier: column.identifier, owner: nil) as? DiskUsageOutlineCell
                ?? DiskUsageOutlineCell(column: column)
            cell.update(item: item, column: column, sizeMode: sizeMode)
            return cell
        }
    }
}
