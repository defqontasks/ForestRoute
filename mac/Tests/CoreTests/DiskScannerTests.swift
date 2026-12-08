import Darwin
import Foundation
import Testing
@testable import ForestRoute

@MainActor
@Test func scanPublishesProgressAndSharesCompletedTree() async throws {
    let root = try makeScanDirectory()
    defer { try? FileManager.default.removeItem(at: root) }
    let nested = root.appending(path: "nested", directoryHint: .isDirectory)
    try FileManager.default.createDirectory(at: nested, withIntermediateDirectories: false)
    try Data(repeating: 1, count: 37).write(to: nested.appending(path: "first"))
    try Data(repeating: 2, count: 19).write(to: nested.appending(path: "second"))

    // FDA is a launch/UI gate. This fixture exercises scanning an ordinary
    // temporary directory, so keep the test independent of the host TCC state.
    let context = AppContext(detectFullDiskAccess: { .available })
    context.selectedRootURL = root
    let result = try await #require(context.scanSelectedRoot())
    #expect(result.fileCount == 2)
    #expect(result.folderCount == 1)
    #expect(result.logicalSize == 56)
    #expect(result.children.first?.children.count == 2)
    #expect(context.scanResults.root?.id == result.id)
    #expect(context.scanResults.preview == nil)
    #expect(context.scanProgress?.itemsScanned == 3)
    #expect(context.scanProgress?.filesScanned == 2)
    #expect(context.scanProgress?.bytesFound == 56)
    let progressPath = try #require(context.scanProgress?.currentPath)
    #expect(URL(filePath: progressPath).resolvingSymlinksInPath().path == nested.resolvingSymlinksInPath().path)

    context.selectedRootURL = nil
    #expect(context.scanResults.root == nil)
    #expect(context.scanProgress == nil)
}

@Test func cancellingCallerStopsTraversalAfterProgress() async throws {
    let root = try makeScanDirectory()
    defer { try? FileManager.default.removeItem(at: root) }
    let fileCount = 10
    for index in 0..<fileCount {
        try Data([1]).write(to: root.appending(path: "file-\(index)"))
    }
    let (updates, report) = AsyncStream<Int>.makeStream()
    let (resumeScanning, resume) = AsyncStream<Void>.makeStream()
    let task = Task {
        defer { report.finish() }
        return try await DiskScanner().scan(rootURL: root) { progress in
            if progress.itemsScanned == 0 {
                // Let the first throttled update arrive after scanning one item.
                try? await Task.sleep(for: .milliseconds(160))
                return
            }
            #expect(progress.itemsScanned < fileCount)
            report.yield(progress.itemsScanned)
            for await _ in resumeScanning { break }
        }
    }

    var iterator = updates.makeAsyncIterator()
    let scanned = await iterator.next()
    task.cancel()
    resume.finish()

    #expect(scanned == 1)
    await #expect(throws: CancellationError.self) { try await task.value }
}

@Test func scanTraversesPackagesAndCountsOnlySymlinkMetadata() async throws {
    let root = try makeScanDirectory()
    let fileManager = FileManager.default
    defer { try? fileManager.removeItem(at: root) }
    let app = root.appending(path: "Fixture.app/Contents", directoryHint: .isDirectory)
    try fileManager.createDirectory(at: app, withIntermediateDirectories: true)
    let payload = app.appending(path: "payload")
    try Data(repeating: 1, count: 8192).write(to: payload)

    let destinations = [
        "directory-link": "Fixture.app",
        "file-link": "Fixture.app/Contents/payload",
        "cycle": ".",
        "dangling-link": "missing",
    ]
    var linkAllocatedSizes: [String: Int64] = [:]
    for (name, destination) in destinations {
        let link = root.appending(path: name)
        try fileManager.createSymbolicLink(atPath: link.path, withDestinationPath: destination)
        var metadata = stat()
        try #require(lstat(link.path, &metadata) == 0)
        linkAllocatedSizes[name] = Int64(metadata.st_blocks) * 512
    }

    let summary = try await DiskScanner().scanWithSummary(rootURL: root)
    let result = summary.root
    let appNode = try #require(result.children.first { $0.name == "Fixture.app" })
    #expect(appNode.isDirectory)
    #expect(appNode.children.first?.name == "Contents")
    #expect(appNode.children.first?.children.first?.name == "payload")
    #expect(appNode.logicalSize == 8192)
    for (name, destination) in destinations {
        let node = try #require(result.children.first { $0.name == name })
        #expect(!node.isDirectory)
        #expect(node.children.isEmpty)
        #expect(node.logicalSize == Int64(destination.utf8.count))
        #expect(node.allocatedSize == linkAllocatedSizes[name])
    }
    #expect(result.fileCount == 5)
    #expect(result.folderCount == 2)
    #expect(result.logicalSize == 8192 + destinations.values.reduce(0) { $0 + Int64($1.utf8.count) })
    #expect(result.allocatedSize == appNode.allocatedSize + linkAllocatedSizes.values.reduce(0, +))
    #expect(summary.skippedCount == 0)
}

@MainActor
@Test func scanFlagsUnreadableFolderAndPublishesSkippedCount() async throws {
    let root = try makeScanDirectory()
    let fileManager = FileManager.default
    let blocked = root.appending(path: "blocked", directoryHint: .isDirectory)
    defer {
        try? fileManager.setAttributes([.posixPermissions: 0o700], ofItemAtPath: blocked.path)
        try? fileManager.removeItem(at: root)
    }
    try fileManager.createDirectory(at: blocked, withIntermediateDirectories: false)
    try Data(repeating: 2, count: 100).write(to: blocked.appending(path: "hidden"))
    try fileManager.setAttributes([.posixPermissions: 0o000], ofItemAtPath: blocked.path)
    try Data(repeating: 3, count: 27).write(to: root.appending(path: "visible"))

    // The inaccessible child below is intentional filesystem behavior, not a
    // Full Disk Access launch-gate case.
    let context = AppContext(detectFullDiskAccess: { .available })
    context.selectedRootURL = root
    let result = try await #require(context.scanSelectedRoot())
    let blockedNode = try #require(result.children.first { $0.name == "blocked" })
    #expect(blockedNode.isDirectory)
    #expect(!blockedNode.isAccessible)
    #expect(blockedNode.children.isEmpty)
    #expect(result.isAccessible)
    #expect(result.logicalSize == 27)
    #expect(result.fileCount == 1)
    #expect(result.folderCount == 1)
    #expect(context.scanResults.skippedCount == 1)
    #expect(context.scanProgress?.itemsScanned == 2)
    #expect(context.scanProgress?.bytesFound == 27)

    context.selectedRootURL = nil
    #expect(context.scanResults.root == nil)
    #expect(context.scanResults.skippedCount == 0)
}

private func makeScanDirectory() throws -> URL {
    let root = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString, directoryHint: .isDirectory)
    try FileManager.default.createDirectory(at: root, withIntermediateDirectories: false)
    return root
}

@Test func progressiveScanPublishesBrowsableMonotonicTrees() async throws {
    let root = try makeScanDirectory()
    defer { try? FileManager.default.removeItem(at: root) }
    try populateProgressiveFixture(at: root)

    let recorder = SnapshotRecorder()
    let final = try await DiskScanner().scanWithSummary(rootURL: root, onSnapshot: { snapshot in
        if await recorder.append(snapshot) == 1 {
            // The first publication precedes traversal of the nested folders.
            try? await Task.sleep(for: .milliseconds(160))
        }
    })
    let partials = await recorder.snapshots
    try #require(partials.count >= 2)
    let first = partials[0].root
    let nested = try #require(first.children.first { $0.name == "nested" })
    #expect(nested.isDirectory)
    #expect(nested.children.isEmpty)
    #expect(first.fileCount == 1)
    #expect(partials[1].root.fileCount > first.fileCount)
    #expect(partials[1].root.children.first { $0.id == nested.id }?.logicalSize == 8192)

    let snapshots = partials + [final]
    for (before, after) in zip(snapshots, snapshots.dropFirst()) {
        #expect(after.skippedCount >= before.skippedCount)
        expectMonotonicTree(before.root, after.root)
    }
}

@Test func progressiveScanFinishesWithTheSameTreeAsFullScan() async throws {
    let root = try makeScanDirectory()
    defer { try? FileManager.default.removeItem(at: root) }
    try populateProgressiveFixture(at: root)

    let scanner = DiskScanner()
    let full = try await scanner.scanWithSummary(rootURL: root)
    let progressive = try await scanner.scanWithSummary(rootURL: root, onSnapshot: { _ in })
    #expect(progressive.skippedCount == full.skippedCount)
    #expect(TreeContents(progressive.root) == TreeContents(full.root))
}

private actor SnapshotRecorder {
    private(set) var snapshots: [ScanSummary] = []

    func append(_ snapshot: ScanSummary) -> Int {
        snapshots.append(snapshot)
        return snapshots.count
    }
}

private func populateProgressiveFixture(at root: URL) throws {
    let nested = root.appending(path: "nested", directoryHint: .isDirectory)
    let deep = nested.appending(path: "deep", directoryHint: .isDirectory)
    try FileManager.default.createDirectory(at: deep, withIntermediateDirectories: true)
    try Data([1]).write(to: root.appending(path: "top"))
    try Data(repeating: 2, count: 8192).write(to: nested.appending(path: "middle"))
    try Data(repeating: 3, count: 12_288).write(to: deep.appending(path: "bottom"))
}

private func expectMonotonicTree(_ before: DiskNode, _ after: DiskNode) {
    #expect(after.id == before.id)
    #expect(after.fileCount >= before.fileCount)
    #expect(after.folderCount >= before.folderCount)
    #expect(after.logicalSize >= before.logicalSize)
    #expect(after.allocatedSize >= before.allocatedSize)
    let children = Dictionary(uniqueKeysWithValues: after.children.map { ($0.id, $0) })
    for child in before.children {
        if let updated = children[child.id] {
            expectMonotonicTree(child, updated)
        } else {
            Issue.record("Previously published child disappeared: \(child.name)")
        }
    }
}

private struct TreeContents: Equatable {
    let url: URL
    let name: String
    let isDirectory: Bool
    let isAccessible: Bool
    let modifiedDate: Date?
    let logicalSize: Int64
    let allocatedSize: Int64
    let fileCount: Int
    let folderCount: Int
    let children: [TreeContents]

    init(_ node: DiskNode) {
        url = node.url
        name = node.name
        isDirectory = node.isDirectory
        isAccessible = node.isAccessible
        modifiedDate = node.modifiedDate
        logicalSize = node.logicalSize
        allocatedSize = node.allocatedSize
        fileCount = node.fileCount
        folderCount = node.folderCount
        children = node.children.map(TreeContents.init)
    }
}

@Test func scanMatchesIndependentPOSIXWalk() async throws {
    let root = try makeScanDirectory()
    let fm = FileManager.default
    let bundle = root.appending(path: "Nested/Fixture.app/Contents")
    let blocked = root.appending(path: "Nested/blocked")
    defer {
        _ = chmod(blocked.path, 0o700)
        try? fm.removeItem(at: root)
    }
    try fm.createDirectory(at: bundle, withIntermediateDirectories: true)
    try fm.createDirectory(at: blocked, withIntermediateDirectories: false)
    try Data(repeating: 42, count: 19_321).write(to: bundle.appending(path: "payload"))
    try Data([77]).write(to: blocked.appending(path: "hidden"))
    try #require(chmod(blocked.path, 0o000) == 0)
    try fm.createSymbolicLink(atPath: root.appending(path: "link").path, withDestinationPath: "Nested/Fixture.app")
    let sparse = root.appending(path: ".sparse").path
    let fd = open(sparse, O_WRONLY | O_CREAT | O_EXCL, 0o600)
    try #require(fd >= 0)
    let truncated = ftruncate(fd, 1_000_000)
    close(fd)
    try #require(truncated == 0)

    let expected = try referenceTotals(at: root, isRoot: true)
    let actual = try await DiskScanner().scanWithSummary(rootURL: root)
    #expect(expected.skipped == 1)
    #expect(actual.root.logicalSize == expected.logical)
    #expect(actual.root.allocatedSize == expected.allocated)
    #expect(actual.root.fileCount == expected.files)
    #expect(actual.root.folderCount == expected.folders)
    #expect(actual.skippedCount == expected.skipped)
}

private struct ReferenceTotals {
    var logical: Int64 = 0
    var allocated: Int64 = 0
    var files = 0
    var folders = 0
    var skipped = 0
}

private func referenceTotals(at url: URL, isRoot: Bool = false) throws -> ReferenceTotals {
    var info = stat()
    try #require(lstat(url.path, &info) == 0)
    if info.st_mode & S_IFMT != S_IFDIR {
        return ReferenceTotals(logical: info.st_size, allocated: Int64(info.st_blocks) * 512, files: 1)
    }

    var totals = ReferenceTotals(folders: isRoot ? 0 : 1)
    let names: [String]
    do {
        names = try FileManager.default.contentsOfDirectory(atPath: url.path)
    } catch {
        totals.skipped = 1
        return totals
    }
    for name in names {
        let child = try referenceTotals(at: url.appending(path: name))
        totals.logical += child.logical
        totals.allocated += child.allocated
        totals.files += child.files
        totals.folders += child.folders
        totals.skipped += child.skipped
    }
    return totals
}
