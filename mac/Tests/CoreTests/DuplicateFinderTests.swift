import Foundation
import Testing
@testable import ForestRoute

@Suite struct DuplicateFinderTests {
    @Test func findsDuplicatesAndSortsByWastedBytes() async throws {
        try await withFixture { root in
            try writeCopies(["a", "long-copy"], bytes: 1_000_000, in: root)
            try writeCopies(["big-a", "big-b", "big-c"], bytes: 1_200_000, in: root)
            try writeCopies(["tiny-a", "tiny-b"], bytes: 999_999, in: root)
            let tree = try await DiskScanner().scan(rootURL: root)
            let groups = try await DuplicateFinder().find(in: tree)

            #expect(groups.map(\.wastedBytes) == [2_400_000, 1_000_000])
            #expect(groups.map { $0.keeper.url.lastPathComponent } == ["big-a", "a"])
            #expect(groups[1].files.map { $0.url.lastPathComponent } == ["a", "long-copy"])
        }
    }

    @Test func rejectsSameSizeAndSameSampleWithDifferentContents() async throws {
        try await withFixture { root in
            try writeCopies(["a", "b"], bytes: 1_000_000, in: root)
            var contents = Data(repeating: 7, count: 1_000_000)
            contents[500_000] = 8
            try contents.write(to: root.appending(path: "different-middle"))
            contents[0] = 9
            try contents.write(to: root.appending(path: "different-sample"))

            let tree = try await DiskScanner().scan(rootURL: root)
            let group = try #require(try await DuplicateFinder().find(in: tree).first)
            #expect(Set(group.files.map { $0.url.lastPathComponent }) == ["a", "b"])
        }
    }

    @Test func ignoresExtraHardlinksSymlinksAndEmptyFiles() async throws {
        try await withFixture { root in
            let original = root.appending(path: "original")
            let hardlink = root.appending(path: "alias")
            let symlink = root.appending(path: "symlink")
            try writeCopies(["original", "copy"], bytes: 128, in: root)
            try writeCopies(["empty-a", "empty-b"], bytes: 0, in: root)
            try FileManager.default.linkItem(at: original, to: hardlink)
            try FileManager.default.createSymbolicLink(at: symlink, withDestinationURL: original)

            let tree = try await DiskScanner().scan(rootURL: root)
            let groups = try await DuplicateFinder(minimumSize: 0).find(in: tree)
            let group = try #require(groups.first)
            let names = Set(group.files.map { $0.url.lastPathComponent })
            #expect(groups.count == 1)
            #expect(names.count == 2)
            #expect(names.contains("copy"))
            #expect(names.intersection(["original", "alias"]).count == 1)
            #expect(group.wastedBytes == 128)
        }
    }

    @Test func packageContentsAreOptIn() async throws {
        try await withFixture { root in
            let package = root.appending(path: "Example.app", directoryHint: .isDirectory)
            try FileManager.default.createDirectory(at: package, withIntermediateDirectories: false)
            try writeCopies(["inside"], bytes: 128, in: package)
            try writeCopies(["outside"], bytes: 128, in: root)

            let tree = try await DiskScanner().scan(rootURL: root)
            #expect(try await DuplicateFinder(minimumSize: 1).find(in: tree).isEmpty)
            let groups = try await DuplicateFinder(minimumSize: 1, includesPackageContents: true).find(in: tree)
            #expect(groups.count == 1)
            #expect(groups.first?.files.count == 2)
        }
    }

    @Test func reportsPhasesAndCancelsDuringContentVerification() async throws {
        try await withFixture { root in
            try writeCopies(["a", "b", "c", "d", "e"], bytes: 1_000_000, in: root)
            let tree = try await DiskScanner().scan(rootURL: root)
            let (updates, continuation) = AsyncStream<DuplicateFinder.Progress>.makeStream()
            let task = Task {
                defer { continuation.finish() }
                return try await DuplicateFinder().find(in: tree) { progress in
                    continuation.yield(progress)
                    if case .contents(let completed, _) = progress, completed > 0 {
                        withUnsafeCurrentTask { $0?.cancel() }
                    }
                }
            }
            await #expect(throws: CancellationError.self) { try await task.value }
            var reported: [DuplicateFinder.Progress] = []
            for await progress in updates { reported.append(progress) }
            #expect(reported.first == .collecting)
            #expect(reported.contains(.samples(completed: 5, total: 5)))
            #expect(reported.contains(.contents(completed: 0, total: 5)))
        }
    }

    @Test func selectionAlwaysLeavesAKeptCopy() async throws {
        try await withFixture { root in
            try writeCopies(["a", "long-copy"], bytes: 1_000_000, in: root)
            let tree = try await DiskScanner().scan(rootURL: root)
            var group = try #require(try await DuplicateFinder().find(in: tree).first)
            let previousKeeper = group.keeper
            let other = try #require(group.files.last)

            for file in group.files { group.select(file, true) }
            #expect(group.selectedExtras.map(\.id) == [other.id])
            group.keep(other)
            #expect(group.selectedExtras.isEmpty)
            group.select(previousKeeper, true)
            #expect(group.selectedExtras.map(\.id) == [previousKeeper.id])
            group.removeTrashed(Set(group.files.map(\.id)))
            #expect(group.files.map(\.id) == [other.id])
        }
    }

    private func withFixture(_ run: (URL) async throws -> Void) async throws {
        let root = FileManager.default.temporaryDirectory
            .appending(path: "ForestRoute-duplicates-\(UUID())", directoryHint: .isDirectory)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: root) }
        try await run(root)
    }

    private func writeCopies(_ names: [String], bytes: Int, in root: URL) throws {
        let contents = Data(repeating: 7, count: bytes)
        for name in names { try contents.write(to: root.appending(path: name)) }
    }
}
