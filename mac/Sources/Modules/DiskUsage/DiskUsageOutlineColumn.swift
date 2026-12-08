import AppKit

enum DiskUsageOutlineColumn: String, CaseIterable {
    case name = "Name"
    case risk = "Risk"
    case size = "Size"
    case alternateSize = "Alternate Size"
    case percent = "% of Parent"
    case items = "Items"
    case modified = "Last Modified"

    var identifier: NSUserInterfaceItemIdentifier { .init(rawValue) }

    var width: CGFloat {
        switch self {
        case .name: 185
        case .risk: 44
        case .size, .alternateSize: 78
        case .percent: 114
        case .items: 65
        case .modified: 130
        }
    }

    @MainActor func makeColumn() -> NSTableColumn {
        let column = NSTableColumn(identifier: identifier)
        column.title = rawValue
        column.width = width
        column.minWidth = self == .name ? 145 : column.width
        column.resizingMask = self == .name ? [.autoresizingMask, .userResizingMask] : .userResizingMask
        if self != .percent && self != .risk {
            column.sortDescriptorPrototype = NSSortDescriptor(key: rawValue, ascending: self == .name)
        }
        return column
    }

    func precedes(_ lhs: DiskNode, _ rhs: DiskNode, ascending: Bool, sizeMode: DiskUsageSizeMode) -> Bool {
        switch self {
        case .name:
            let order = lhs.name.localizedStandardCompare(rhs.name)
            return order == (ascending ? .orderedAscending : .orderedDescending)
        case .size:
            return ordered(sizeMode.bytes(in: lhs), sizeMode.bytes(in: rhs), ascending: ascending)
        case .alternateSize:
            return ordered(sizeMode.alternate.bytes(in: lhs), sizeMode.alternate.bytes(in: rhs), ascending: ascending)
        case .items:
            return ordered(lhs.fileCount + lhs.folderCount, rhs.fileCount + rhs.folderCount, ascending: ascending)
        case .modified:
            guard let left = lhs.modifiedDate else { return false }
            guard let right = rhs.modifiedDate else { return true }
            return ordered(left, right, ascending: ascending)
        case .percent, .risk:
            return false
        }
    }

    private func ordered<Value: Comparable>(_ lhs: Value, _ rhs: Value, ascending: Bool) -> Bool {
        ascending ? lhs < rhs : lhs > rhs
    }
}
