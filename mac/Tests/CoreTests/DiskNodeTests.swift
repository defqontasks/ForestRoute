import Foundation
import Testing
@testable import ForestRoute

@Test func diskNodeRollsUpSizesAndCountsAcrossNestedDirectories() {
    let rootURL = URL(filePath: "/root")
    let nestedURL = rootURL.appending(path: "nested")
    let nestedFile = DiskNode(
        url: nestedURL.appending(path: "file"), isDirectory: false, logicalSize: 100, allocatedSize: 128
    )
    let emptyFolder = DiskNode(url: nestedURL.appending(path: "empty"), isDirectory: true)
    let nested = DiskNode(
        url: nestedURL, isDirectory: true, logicalSize: 4, allocatedSize: 8, children: [emptyFolder, nestedFile]
    )
    let rootFile = DiskNode(
        url: rootURL.appending(path: "file"), isDirectory: false, logicalSize: 60, allocatedSize: 64
    )
    let deniedFolder = DiskNode(url: rootURL.appending(path: "denied"), isDirectory: true, isAccessible: false)
    let root = DiskNode(url: rootURL, isDirectory: true, children: [rootFile, deniedFolder, nested])

    #expect(nestedFile.fileCount == 1)
    #expect(nestedFile.folderCount == 0)
    #expect(emptyFolder.fileCount == 0)
    #expect(emptyFolder.folderCount == 0)
    #expect(!deniedFolder.isAccessible)
    #expect(nested.logicalSize == 104)
    #expect(nested.allocatedSize == 136)
    #expect(nested.fileCount == 1)
    #expect(nested.folderCount == 1)
    #expect(root.logicalSize == 164)
    #expect(root.allocatedSize == 200)
    #expect(root.fileCount == 2)
    #expect(root.folderCount == 3)
    #expect(root.children.map(\.id) == [nested.id, rootFile.id, deniedFolder.id])
}

@Test func diskNodeSortsByAllocatedSizeWithLogicalSizeFallback() {
    let rootURL = URL(filePath: "/root")
    let smallAllocation = DiskNode(
        url: rootURL.appending(path: "small-allocation"), isDirectory: false, logicalSize: 1_000, allocatedSize: 20
    )
    let largeAllocation = DiskNode(
        url: rootURL.appending(path: "large-allocation"), isDirectory: false, logicalSize: 15, allocatedSize: 100
    )
    let noAllocation = DiskNode(
        url: rootURL.appending(path: "no-allocation"), isDirectory: false, logicalSize: 80
    )
    let root = DiskNode(url: rootURL, isDirectory: true, children: [smallAllocation, noAllocation, largeAllocation])

    #expect(root.children.map(\.name) == ["large-allocation", "no-allocation", "small-allocation"])
    #expect(root.allocatedSize == 120)
    #expect(smallAllocation.percentOfParent(100) == 0.2)
    #expect(noAllocation.percentOfParent(100) == 0.8)
    #expect(noAllocation.percentOfParent(0) == 0)
    #expect(noAllocation.percentOfParent(40) == 1)
}

@Test func removingNestedFolderUpdatesAncestorsAndKeepsRemainingIdentities() throws {
    let rootURL = URL(filePath: "/root")
    let parentURL = rootURL.appending(path: "parent")
    let removedURL = parentURL.appending(path: "removed")
    let removedFile = DiskNode(
        url: removedURL.appending(path: "file"), isDirectory: false, logicalSize: 100, allocatedSize: 128
    )
    let removedFolder = DiskNode(
        url: removedURL, isDirectory: true, isAccessible: false, children: [removedFile]
    )
    let parent = DiskNode(
        url: parentURL, isDirectory: true, logicalSize: 4, allocatedSize: 8, children: [removedFolder]
    )
    let sibling = DiskNode(
        url: rootURL.appending(path: "sibling"), isDirectory: false, logicalSize: 60, allocatedSize: 64
    )
    let root = DiskNode(url: rootURL, isDirectory: true, children: [sibling, parent])
    let path = [parent.id, removedFolder.id][...]
    let updated = try #require(root.removingDescendant(at: path))
    let updatedParent = try #require(updated.node(at: path.prefix(1)))

    #expect(root.node(at: path)?.id == removedFolder.id)
    #expect(updated.node(at: path) == nil)
    #expect(updated.removingDescendant(at: path) == nil)
    #expect(updated.id == root.id)
    #expect(updated.children.map(\.id) == [sibling.id, parent.id])
    #expect(updated.logicalSize == 64)
    #expect(updated.allocatedSize == 72)
    #expect(updated.fileCount == 1)
    #expect(updated.folderCount == 1)
    #expect(updatedParent.logicalSize == 4)
    #expect(updatedParent.allocatedSize == 8)
    #expect(updatedParent.children.isEmpty)
    #expect(root.skippedFolderCount == 1)
    #expect(updated.skippedFolderCount == 0)
}
