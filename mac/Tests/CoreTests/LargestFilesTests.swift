import Foundation
import Testing
@testable import ForestRoute

struct LargestFilesTests {
    private let riskContext = DeleteRiskContext(homeDirectoryURL: URL(fileURLWithPath: "/Users/fixture"))

    @Test(arguments: [1, 2, 50, 100, 500, 1000, 2000])
    func heapMatchesFullSort(limit: Int) throws {
        let files = (0..<1200).map { index in
            file("/fixture/\(index).bin", allocated: Int64(index * 71 % 367), logical: Int64(2000 - index))
        }
        let nested = directory("/fixture/nested", children: Array(files.suffix(600)))
        let root = directory("/fixture", children: Array(files.prefix(600)) + [nested])
        let expected = files.sorted { lhs, rhs in
            if lhs.allocatedSize != rhs.allocatedSize { return lhs.allocatedSize > rhs.allocatedSize }
            return lhs.id < rhs.id
        }.prefix(limit).map(\.id)

        let ranked = try LargestFiles.ranked(in: root, limit: limit, riskContext: riskContext)

        #expect(ranked.map(\.id) == expected)
    }

    @Test func filterRunsBeforeLimitAndMatchesNameOrPath() throws {
        let large = file("/fixture/large.bin", allocated: 5000)
        let byName = file("/fixture/Café.log", allocated: 32)
        let byPath = file("/fixture/cafe-build/build.bin", allocated: 64)
        let root = directory("/fixture", children: [large, byName, byPath])

        let one = try LargestFiles.ranked(in: root, limit: 1, filter: " CAFE ", riskContext: riskContext)
        let two = try LargestFiles.ranked(in: root, limit: 2, filter: "cafe", riskContext: riskContext)
        let missing = try LargestFiles.ranked(in: root, limit: 100, filter: ".zip", riskContext: riskContext)

        #expect(one.map(\.id) == [byPath.id])
        #expect(two.map(\.id) == [byPath.id, byName.id])
        #expect(missing.isEmpty)
    }

    @Test func preservesSharedTreePathAndFileMetadata() throws {
        let path = "/Users/fixture/Library/Mail/archive.EML"
        let date = Date(timeIntervalSince1970: 100)
        let message = DiskNode(
            isDirectory: false, logicalSize: 64, allocatedSize: 4096, modifiedDate: date,
            name: "archive.EML", cachedParentPath: "/Users/fixture/Library/Mail"
        )
        let sparse = file("/Users/fixture/sparse", allocated: 0, logical: 1_000_000)
        let mail = directory("/Users/fixture/Library/Mail", children: [message])
        let root = directory("/Users/fixture", children: [sparse, mail])

        let ranked = try LargestFiles.ranked(in: root, limit: 2, riskContext: riskContext)
        let first = try #require(ranked.first)

        #expect(ranked.map(\.id) == [message.id, sparse.id])
        #expect(first.nodePath == [root.id, mail.id, message.id])
        #expect(root.node(at: first.nodePath.dropFirst())?.id == message.id)
        #expect(first.path == path)
        #expect(first.fileExtension == "eml")
        #expect(first.modifiedDate == date)
        #expect(first.node.logicalSize == 64)
        #expect(first.riskLevel == .danger)
    }

    @Test func emptyDirectoryAndNonPositiveLimitReturnNoFiles() throws {
        let empty = directory("/fixture", children: [])
        let single = file("/fixture/single", allocated: 100)

        #expect(try LargestFiles.ranked(in: empty, limit: 100, riskContext: riskContext).isEmpty)
        #expect(try LargestFiles.ranked(in: single, limit: 0, riskContext: riskContext).isEmpty)
        #expect(try LargestFiles.ranked(in: single, limit: -1, riskContext: riskContext).isEmpty)
        #expect(try LargestFiles.ranked(in: single, limit: 1, riskContext: riskContext).first?.nodePath == [single.id])
    }

    @Test func observesCancellation() async {
        let root = directory("/fixture", children: [file("/fixture/single", allocated: 100)])
        let job = Task {
            withUnsafeCurrentTask { $0?.cancel() }
            return try LargestFiles.ranked(in: root, limit: 100, riskContext: riskContext)
        }

        await #expect(throws: CancellationError.self) { try await job.value }
    }

    private func directory(_ path: String, children: [DiskNode]) -> DiskNode {
        DiskNode(url: URL(fileURLWithPath: path), isDirectory: true, children: children, childrenAreSorted: true)
    }

    private func file(_ path: String, allocated: Int64, logical: Int64 = 0) -> DiskNode {
        DiskNode(url: URL(fileURLWithPath: path), isDirectory: false, logicalSize: logical, allocatedSize: allocated)
    }
}
