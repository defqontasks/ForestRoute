import AppKit
import Testing
@testable import ForestRoute

@MainActor
@Test func liveOutlineKeepsExpansionAndSelection() throws {
    let url = URL(filePath: "/tmp/ForestRouteOutlineFixture")
    let selectedFile = DiskNode(url: url.appending(path: "selected"), isDirectory: false, logicalSize: 1)
    let openID = UUID()
    let pendingID = UUID()
    let rootID = UUID()
    let openFolder = DiskNode(
        id: openID, url: url.appending(path: "open"), isDirectory: true,
        children: [selectedFile], scanRevision: 1
    )
    let pending = DiskNode(id: pendingID, url: url.appending(path: "pending"), isDirectory: true)
    let initial = DiskNode(id: rootID, url: url, isDirectory: true, children: [openFolder, pending], scanRevision: 1)

    let coordinator = DiskUsageOutline.Coordinator(
        root: initial, snapshotID: UUID(), projectionID: nil, sizeMode: .logical
    )
    let scrollView = coordinator.makeScrollView()
    let outline = try #require(scrollView.documentView as? NSOutlineView)
    let openItem = try #require(outline.item(atRow: 1) as? DiskUsageOutlineItem)
    let pendingItem = try #require(outline.item(atRow: 2) as? DiskUsageOutlineItem)
    #expect(!outline.isExpandable(pendingItem))
    outline.expandItem(openItem)
    let fileItem = try #require(outline.item(atRow: 2) as? DiskUsageOutlineItem)
    #expect(fileItem.node.id == selectedFile.id)
    outline.selectRowIndexes(IndexSet(integer: 2), byExtendingSelection: false)

    let newFile = DiskNode(url: url.appending(path: "new"), isDirectory: false, logicalSize: 10)
    let listed = DiskNode(
        id: pendingID, url: pending.url, isDirectory: true, children: [newFile], scanRevision: 2
    )
    let preview = DiskNode(id: rootID, url: url, isDirectory: true, children: [openFolder, listed], scanRevision: 2)
    coordinator.update(
        root: preview, snapshotID: UUID(), projectionID: nil, isLive: true,
        sizeMode: .logical, selectionRequest: nil, in: outline
    )
    #expect(outline.isItemExpanded(openItem))
    #expect(outline.selectedRow == outline.row(forItem: fileItem))
    #expect(outline.isExpandable(pendingItem))
    outline.expandItem(pendingItem)
    #expect(outline.numberOfRows == 5)

    let final = DiskNode(id: rootID, url: url, isDirectory: true, children: [
        DiskNode(id: openID, url: openFolder.url, isDirectory: true, children: [selectedFile]),
        DiskNode(id: pendingID, url: pending.url, isDirectory: true, children: [newFile]),
    ])
    coordinator.update(
        root: final, snapshotID: UUID(), projectionID: nil, isLive: false,
        sizeMode: .logical, selectionRequest: nil, in: outline
    )
    #expect(outline.row(forItem: pendingItem) == 1)
    #expect(outline.isItemExpanded(openItem))
    #expect(outline.isItemExpanded(pendingItem))
    #expect(outline.selectedRow == outline.row(forItem: fileItem))
    #expect(outline.selectedRow >= 0)
}
