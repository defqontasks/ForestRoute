import AppKit

final class DiskUsageOutlineRow: NSTableRowView {
    override func drawBackground(in dirtyRect: NSRect) {
        let row = (superview as? NSOutlineView)?.row(for: self) ?? 0
        NSColor(row % 2 == 1 ? ForestTheme.alternateRow : ForestTheme.row).setFill()
        dirtyRect.fill()
    }

    override func drawSelection(in dirtyRect: NSRect) {
        guard selectionHighlightStyle != .none else { return }
        NSColor(ForestTheme.selectedRow.opacity(isEmphasized ? 1 : 0.65)).setFill()
        dirtyRect.fill()
    }
}
