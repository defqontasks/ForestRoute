import CoreServices
import CryptoKit
import Foundation
import Testing
@testable import ForestRoute

@Test(arguments: [false, true])
func incrementalRefreshMatchesFreshScan(useEvents: Bool) async throws {
    try await withScanCacheFixture { root, cache in
        let initial = try #require(try await CachedScan(cache: cache, detector: FixedChanges(.full)).scan(rootURL: root))
        #expect(initial.root.fileCount == 5)

        let files = FileManager.default
        try files.removeItem(at: root.appending(path: "remove.txt"))
        try files.removeItem(at: root.appending(path: "old"))
        try files.moveItem(at: root.appending(path: "rename"), to: root.appending(path: "renamed"))
        try files.createDirectory(at: root.appending(path: "added"), withIntermediateDirectories: false)
        try Data([7]).write(to: root.appending(path: "added/new.txt"))
        try Data([8]).write(to: root.appending(path: "added.txt"))

        let deep = root.appending(path: "nested/deep", directoryHint: .isDirectory)
        let before = try DirectoryEntries.metadata(at: deep.path).st_mtimespec
        let resized = deep.appending(path: "resize.txt")
        if useEvents {
            let handle = try FileHandle(forWritingTo: resized)
            try handle.truncate(atOffset: 16_385)
            try handle.close()
        } else {
            try Data(repeating: 1, count: 16_385).write(to: resized, options: .atomic)
        }
        let after = try DirectoryEntries.metadata(at: deep.path).st_mtimespec
        #expect((before.tv_sec == after.tv_sec && before.tv_nsec == after.tv_nsec) == useEvents)

        var directories = ChangedDirectories()
        directories.insert([])
        directories.insert(["nested", "deep"][...])
        let detector = FixedChanges(useEvents ? .events(directories) : .metadata)
        let previews = CachedPreviews()
        let result = try #require(try await CachedScan(cache: cache, detector: detector).scan(rootURL: root) {
            await previews.add($0)
        })
        let preview = try #require(await previews.summaries.first)
        let fresh = try await DiskScanner().scanWithSummary(rootURL: root)

        #expect(entries(in: preview.root) == entries(in: initial.root))
        #expect(entries(in: result.root) == entries(in: fresh.root))
        #expect(result.skippedCount == fresh.skippedCount)
        let cachedStable = try #require(preview.root.children.first { $0.name == "stable" })
        let refreshedStable = try #require(result.root.children.first { $0.name == "stable" })
        #expect(cachedStable.children.first?.id == refreshedStable.children.first?.id)
        #expect(entries(in: try #require(try cache.load(root: root, exclusions: ScanExclusions())).summary.root) == entries(in: fresh.root))
    }
}

@Test func directoryFallbackReusesUnchangedListings() async throws {
    try await withScanCacheFixture { root, _ in
        for index in 0..<4 {
            try FileManager.default.createDirectory(at: root.appending(path: "extra-\(index)"),
                                                    withIntermediateDirectories: false)
        }
        let subdirectories = try DirectoryEntries.readSubdirectories(path: root.path)
        #expect(subdirectories.count == 8)
        #expect(subdirectories["remove.txt"] == nil)
        let scanner = DiskScanner()
        let initial = try await scanner.scanWithSummary(rootURL: root)
        let deep = root.appending(path: "nested/deep", directoryHint: .isDirectory)
        let resized = deep.appending(path: "resize.txt")
        let handle = try FileHandle(forWritingTo: resized)
        try handle.truncate(atOffset: 16_385)
        try handle.close()

        let unchanged = try await scanner.refresh(rootURL: root, cached: initial, changes: .metadata) { _ in }
        #expect(unchanged.directoriesRelisted == 0)
        #expect(entries(in: unchanged.root) == entries(in: initial.root))

        // Once a directory entry changes, its bulk relist also observes the earlier file write.
        try Data([1]).write(to: deep.appending(path: "added.txt"))
        let changed = try await scanner.refresh(rootURL: root, cached: unchanged, changes: .metadata) { _ in }
        let fresh = try await scanner.scanWithSummary(rootURL: root)
        #expect(changed.directoriesRelisted == 1)
        #expect(entries(in: changed.root) == entries(in: fresh.root))
    }
}

@Test func eventRefreshProbesOnlyTheRoutedMount() async throws {
    try await withScanCacheFixture { root, _ in
        let scanner = DiskScanner()
        let initial = try await scanner.scanWithSummary(rootURL: root)
        let unchanged = try await scanner.refresh(rootURL: root, cached: initial, changes: .events(.init())) { _ in }
        #expect(unchanged.directoriesRelisted == 0)

        try Data([1]).write(to: root.appending(path: "nested/deep/added.txt"))
        try Data([1]).write(to: root.appending(path: "stable/added.txt"))
        var routes = ChangedDirectories()
        routes.insert(["nested"][...], probeMetadata: true)
        let refreshed = try await scanner.refresh(rootURL: root, cached: initial, changes: .events(routes)) { _ in }
        #expect(refreshed.directoriesRelisted == 1)
        let tree = entries(in: refreshed.root)
        #expect(tree[root.appending(path: "nested/deep/added.txt").path] != nil)
        #expect(tree[root.appending(path: "stable/added.txt").path] == nil)
    }
}

@Test(arguments: [false, true])
func eventRefreshRelistsOnlyTheAffectedBranch(rescanSubtree: Bool) async throws {
    try await withScanCacheFixture { root, _ in
        let scanner = DiskScanner()
        let file = root.appending(path: "nested/deep/resize.txt")
        try FileManager.default.linkItem(at: file, to: root.appending(path: "nested/deep/alias.txt"))
        let initial = try await scanner.scanWithSummary(rootURL: root)
        let handle = try FileHandle(forWritingTo: file)
        try handle.truncate(atOffset: 16_385)
        try handle.close()

        let history = FSEventChanges.History()
        let flags = rescanSubtree ? kFSEventStreamEventFlagMustScanSubDirs : kFSEventStreamEventFlagItemIsHardlink
        let eventPath = rescanSubtree ? "fixture/nested" : "fixture/nested/deep/resize.txt"
        history.record(path: eventPath, flags: UInt32(flags), id: 11)
        history.record(path: "/", flags: UInt32(kFSEventStreamEventFlagHistoryDone), id: 0)
        let decision = history.decision(relativeRoot: "fixture", ignoredPath: nil)
        let refreshed = try await scanner.refresh(rootURL: root, cached: initial, changes: decision.changes) { _ in }
        let fresh = try await scanner.scanWithSummary(rootURL: root)

        #expect(refreshed.directoriesRelisted == (rescanSubtree ? 3 : 1))
        #expect(entries(in: refreshed.root) == entries(in: fresh.root))
    }
}

@Test func cacheRoundTripAndExclusionInvalidation() async throws {
    try await withScanCacheFixture { root, cache in
        try Data([1]).write(to: root.appending(path: "space # café.txt"))
        let summary = try await DiskScanner().scanWithSummary(rootURL: root)
        let checkpoint = ScanCheckpoint(eventID: UInt64.max - 1, deviceUUID: UUID().uuidString)
        try cache.save(.init(summary: summary, checkpoint: checkpoint), root: root, exclusions: ScanExclusions())
        let restored = try #require(try cache.load(root: root, exclusions: ScanExclusions()))
        #expect(restored.checkpoint == checkpoint)
        #expect(entries(in: restored.summary.root) == entries(in: summary.root))
        #expect(Set(restored.summary.root.children.map(\.id)).count == restored.summary.root.children.count)

        let exclusions = ScanExclusions(globs: ["nested", "old"])
        #expect(try cache.load(root: root, exclusions: exclusions) == nil)
        let rebuilt = try #require(try await CachedScan(cache: cache, exclusions: exclusions).scan(rootURL: root))
        #expect(rebuilt.root.children.allSatisfy { !["nested", "old"].contains($0.name) })
        #expect(try cache.load(root: root, exclusions: exclusions) != nil)
    }
}

@Test func cacheRejectsOldVersionAndCorruptData() async throws {
    try await withScanCacheFixture { root, cache in
        let summary = try await DiskScanner().scanWithSummary(rootURL: root)
        let checkpoint = ScanCheckpoint(eventID: 1, deviceUUID: nil)
        try cache.save(.init(summary: summary, checkpoint: checkpoint), root: root, exclusions: ScanExclusions())
        let file = cache.file(for: root)
        var old = try Data(contentsOf: file).dropLast(32)
        old[0] = 0
        old.append(contentsOf: SHA256.hash(data: old))
        try old.write(to: file, options: .atomic)
        #expect(try cache.load(root: root, exclusions: ScanExclusions()) == nil)

        try cache.save(.init(summary: summary, checkpoint: checkpoint), root: root, exclusions: ScanExclusions())
        var corrupt = try Data(contentsOf: file)
        corrupt[corrupt.count / 2] ^= 0xff
        try corrupt.write(to: file, options: .atomic)
        #expect(try cache.load(root: root, exclusions: ScanExclusions()) == nil)
        _ = try await CachedScan(cache: cache, detector: FixedChanges(.full)).scan(rootURL: root)
        #expect(try cache.load(root: root, exclusions: ScanExclusions()) != nil)
    }
}

@Test func scanCacheKeepsThreeCompletedScansAndLoadsAnOlderBaseline() async throws {
    try await withScanCacheFixture { root, cache in
        let exclusions = ScanExclusions()
        let scanner = CachedScan(cache: cache, exclusions: exclusions, detector: FixedChanges(.full))
        var snapshots: [ScanSnapshot] = []
        for index in 0...ScanCache.snapshotLimit {
            if index == 1 {
                try Data([1]).write(to: root.appending(path: "new"))
            }
            let summary = try #require(try await scanner.scan(rootURL: root, ignoreCache: index == 2))
            snapshots.append(try #require(summary.snapshot))
        }

        let reopened = ScanCache(directory: cache.directory)
        let latest = try #require(try reopened.load(root: root, exclusions: exclusions))
        let latestSnapshot = try #require(latest.summary.snapshot)
        #expect(latestSnapshot.id == snapshots[3].id)
        #expect(latestSnapshot.elapsedSeconds == snapshots[3].elapsedSeconds)
        #expect(try #require(latestSnapshot.elapsedSeconds) > 0)
        let reportComparison = try #require(try ScanReport.compare(latest.summary, using: reopened))
        #expect(reportComparison.baselineDate == snapshots[2].date)
        #expect(reportComparison.diff.delta == 0)
        let history = try reopened.history(root: root, before: latestSnapshot)
        #expect(history.map(\.id) == [snapshots[2].id, snapshots[1].id])
        #expect(history.map(\.date) == [snapshots[2].date, snapshots[1].date])
        let baseline = try #require(try reopened.load(root: root, exclusions: exclusions, snapshotID: history[1].id))
        #expect(baseline.summary.root.fileCount == 6)
        #expect(try reopened.load(root: root, exclusions: exclusions, snapshotID: snapshots[0].id) == nil)
        #expect(try reopened.history(root: root, before: snapshots[2]).map(\.id) == [snapshots[1].id])

        let otherExclusions = ScanExclusions(excludeDropbox: false)
        let differentScan = try #require(try await CachedScan(cache: cache, exclusions: otherExclusions, detector: FixedChanges(.full))
            .scan(rootURL: root))
        let differentSnapshot = try #require(differentScan.snapshot)
        #expect(try reopened.history(root: root, before: differentSnapshot).isEmpty)
        #expect(try ScanReport.compare(differentScan, using: reopened) == nil)
        #expect(try reopened.load(root: root, exclusions: exclusions) == nil)
        let resumedScan = try #require(try await scanner.scan(rootURL: root))
        let resumedSnapshot = try #require(resumedScan.snapshot)
        #expect(try reopened.history(root: root, before: resumedSnapshot).map(\.id) == [latestSnapshot.id])
    }
}

@Test func versionOneCacheBecomesASelectableBaseline() async throws {
    struct LegacyHeader: Encodable {
        let root: String
        let exclusions: ScanExclusions
        let checkpoint: ScanCheckpoint
    }

    try await withScanCacheFixture { root, cache in
        let initial = try await DiskScanner().scanWithSummary(rootURL: root)
        let exclusions = ScanExclusions()
        let detector = FixedChanges(.full)
        let header = try PropertyListEncoder().encode(
            LegacyHeader(root: root.path, exclusions: exclusions, checkpoint: detector.checkpoint(root: root))
        )
        var legacy = ScanCacheWriter()
        legacy.integer(UInt32(1))
        legacy.integer(UInt32(header.count))
        legacy.data.append(header)
        try legacy.node(initial.root, isRoot: true)
        legacy.data.append(contentsOf: SHA256.hash(data: legacy.data))
        try FileManager.default.createDirectory(at: cache.directory, withIntermediateDirectories: true)
        let legacyFile = cache.file(for: root)
        try legacy.data.write(to: legacyFile)
        let legacyDate = Date(timeIntervalSince1970: 1_700_000_000)
        try FileManager.default.setAttributes([.modificationDate: legacyDate], ofItemAtPath: legacyFile.path)
        try Data([1]).write(to: root.appending(path: "new"))

        // A legacy system scan remains a comparison baseline, but cannot seed the current tree.
        let system = URL(filePath: "/System", directoryHint: .isDirectory)
        let systemHeader = try PropertyListEncoder().encode(
            LegacyHeader(root: system.path, exclusions: exclusions, checkpoint: detector.checkpoint(root: system))
        )
        var systemLegacy = ScanCacheWriter()
        systemLegacy.integer(UInt32(1))
        systemLegacy.integer(UInt32(systemHeader.count))
        systemLegacy.data.append(systemHeader)
        try systemLegacy.node(initial.root, isRoot: true)
        systemLegacy.data.append(contentsOf: SHA256.hash(data: systemLegacy.data))
        try systemLegacy.data.write(to: cache.file(for: system))
        #expect(try cache.load(root: system, exclusions: exclusions) == nil)
        let systemHistory = try cache.history(root: system, before: ScanSnapshot(exclusions: exclusions))
        let baseline = try #require(systemHistory.first)
        #expect(try cache.load(root: system, exclusions: exclusions, snapshotID: baseline.id) != nil)

        let fresh = try #require(try await CachedScan(cache: cache, detector: detector).scan(rootURL: root))
        let current = try #require(fresh.snapshot)
        let history = try cache.history(root: root, before: current)
        #expect(history.count == 1)
        let previous = try #require(history.first)
        #expect(previous.date == legacyDate)
        let restored = try #require(try cache.load(root: root, exclusions: exclusions, snapshotID: previous.id))
        #expect(entries(in: restored.summary.root) == entries(in: initial.root))
        #expect(fresh.root.fileCount == restored.summary.root.fileCount + 1)
    }
}

private struct FixedChanges: ScanChangeDetecting {
    let result: ScanChanges

    init(_ result: ScanChanges) { self.result = result }

    func checkpoint(root: URL) -> ScanCheckpoint { .init(eventID: 1, deviceUUID: "fixture") }

    func changes(root: URL, since previous: ScanCheckpoint, until current: ScanCheckpoint) throws -> ScanChangeDecision {
        .init(changes: result, reason: "fixture")
    }
}

private actor CachedPreviews {
    private(set) var summaries: [ScanSummary] = []

    func add(_ summary: ScanSummary) { summaries.append(summary) }
}

private struct CachedEntry: Equatable {
    let directory: Bool
    let logical: Int64
    let allocated: Int64
    let files: Int
    let folders: Int
    let readable: Bool
    let modified: Date?
}

private func entries(in root: DiskNode) -> [String: CachedEntry] {
    var result: [String: CachedEntry] = [:]
    func collect(_ node: DiskNode) {
        result[node.url.path] = CachedEntry(directory: node.isDirectory, logical: node.logicalSize,
            allocated: node.allocatedSize, files: node.fileCount, folders: node.folderCount,
            readable: node.isAccessible, modified: node.modifiedDate)
        for child in node.children { collect(child) }
    }
    collect(root)
    return result
}

private func withScanCacheFixture(
    _ run: (URL, ScanCache) async throws -> Void
) async throws {
    let files = FileManager.default
    let directory = files.temporaryDirectory.appending(path: "ForestRoute-test-cache-\(UUID())", directoryHint: .isDirectory)
        .standardizedFileURL.resolvingSymlinksInPath()
    let root = directory.appending(path: "fixture", directoryHint: .isDirectory)
    let cache = ScanCache(directory: directory.appending(path: "scans", directoryHint: .isDirectory))
    defer { try? files.removeItem(at: directory) }

    for name in ["nested/deep", "old", "rename", "stable"] {
        try files.createDirectory(at: root.appending(path: name), withIntermediateDirectories: true)
    }
    for name in ["nested/deep/resize.txt", "old/item", "rename/item", "stable/item", "remove.txt"] {
        try Data(repeating: 1, count: 4096).write(to: root.appending(path: name))
    }
    try await run(root, cache)
}
