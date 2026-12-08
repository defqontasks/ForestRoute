import Foundation

final class DiskUsageOutlineItem: NSObject {
    private(set) var node: DiskNode
    private(set) weak var parent: DiskUsageOutlineItem?
    private var childItems: [UUID: DiskUsageOutlineItem] = [:]
    private var childOrder: [Int] = []
    private var orderVersion: Int?
    lazy var deleteRisk = DeleteRisk.classify(
        url: node.url, isDirectory: node.isDirectory, context: LocalDeleteRisk.context
    )

    init(node: DiskNode, parent: DiskUsageOutlineItem? = nil) {
        self.node = node
        self.parent = parent
    }

    var path: [UUID] {
        var path: [UUID] = []
        var item: DiskUsageOutlineItem? = self
        while let current = item {
            path.append(current.node.id)
            item = current.parent
        }
        return path.reversed()
    }

    func updateNode(_ updated: DiskNode) {
        guard node.scanRevision != updated.scanRevision || node.isAccessible != updated.isAccessible
                || node.fileCount != updated.fileCount || node.folderCount != updated.folderCount else { return }
        node = updated
        guard !childItems.isEmpty else { return }
        var retained: [UUID: DiskUsageOutlineItem] = [:]
        for child in updated.children {
            guard let item = childItems[child.id] else { continue }
            item.updateNode(child)
            retained[child.id] = item
        }
        childItems = retained
    }

    func updateLiveNode(_ updated: DiskNode, onChange: (DiskUsageOutlineItem, Bool) -> Void) {
        guard node.scanRevision != updated.scanRevision else { return }
        let canNowExpand = node.children.isEmpty && !updated.children.isEmpty
        node = updated
        if canNowExpand { orderVersion = nil }
        onChange(self, canNowExpand)

        // A directory's listing is installed once, so previously sorted indexes stay valid.
        guard !childItems.isEmpty else { return }
        for child in updated.children where child.isDirectory {
            childItems[child.id]?.updateLiveNode(child, onChange: onChange)
        }
    }

    func child(at index: Int, orderVersion: Int, by precedes: (DiskNode, DiskNode) -> Bool) -> DiskUsageOutlineItem {
        let children = node.children
        if self.orderVersion != orderVersion {
            childOrder = children.indices.sorted { precedes(children[$0], children[$1]) }
            self.orderVersion = orderVersion
        }
        let childNode = children[childOrder[index]]
        if let child = childItems[childNode.id] {
            return child
        }
        // AppKit uses item identity to preserve expansion across reloads.
        let child = DiskUsageOutlineItem(node: childNode, parent: self)
        childItems[childNode.id] = child
        return child
    }
}
