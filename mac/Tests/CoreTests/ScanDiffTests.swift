import Foundation
import Testing
@testable import ForestRoute

@Test func scanDiffReportsAddedRemovedAndResizedFolders() throws {
    let before = folder("before", [
        folder("shrunk", [file("item", 70)]),
        folder("grown", [file("item", 20)]),
        folder("removed", [file("item", 60)]),
        folder("unchanged", [file("item", 10)]),
    ])
    let after = folder("after", [
        folder("shrunk", [file("item", 10)]),
        folder("grown", [file("item", 50)]),
        folder("added", [folder("nested", [file("large", 50), file("small", 5)])]),
        folder("empty", []),
        folder("unchanged", [file("item", 10)]),
        file("largest", 65),
    ])

    let diff = try ScanDiff.compare(before: before, after: after, largeFileMinimum: 50)

    #expect(diff.before == 160)
    #expect(diff.after == 190)
    #expect(diff.delta == 30)
    #expect(diff.folders.map(\.path) == ["removed", "shrunk", "added", "added/nested", "grown", "empty"])
    #expect(diff.folders.map(\.kind) == [.removed, .shrank, .added, .added, .grew, .added])
    #expect(diff.folders.map(\.delta) == [-60, -60, 55, 55, 30, 0])
    #expect(diff.newLargeFiles.map(\.path) == ["largest", "added/nested/large"])
    #expect(diff.addedFileCount == 3)
    #expect(diff.removedFileCount == 1)
}

@Test func scanDiffTreatsRenamesAndTypeChangesAsRemovalAndAddition() throws {
    let before = folder("root", [
        folder("old folder", [file("same", 100)]),
        file("old file", 110),
        file("replaced", 120),
    ])
    let after = folder("root", [
        folder("new folder", [file("same", 100)]),
        file("new file", 110),
        folder("replaced", [file("item", 120)]),
    ])

    let diff = try ScanDiff.compare(before: before, after: after, largeFileMinimum: 100)

    #expect(diff.delta == 0)
    #expect(diff.folders.map(\.path) == ["replaced", "new folder", "old folder"])
    #expect(diff.folders.map(\.kind) == [.added, .added, .removed])
    #expect(diff.newLargeFiles.map(\.path) == ["replaced/item", "new file", "new folder/same"])
    #expect(diff.addedFileCount == 3)
    #expect(diff.removedFileCount == 3)
}

private func folder(_ name: String, _ children: [DiskNode]) -> DiskNode {
    DiskNode(url: URL(filePath: "/" + name), isDirectory: true, children: children)
}

private func file(_ name: String, _ size: Int64) -> DiskNode {
    DiskNode(url: URL(filePath: "/" + name), isDirectory: false, logicalSize: size * 2, allocatedSize: size)
}
