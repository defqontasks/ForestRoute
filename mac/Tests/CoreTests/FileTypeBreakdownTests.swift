import Foundation
import Testing
@testable import ForestRoute

// Launch Services uses a shared type database. Keep its fixture lookups serial.
@Suite(.serialized)
struct FileTypeBreakdownTests {
    @Test(arguments: [
        ("JPG", FileTypeCategory.images), ("mp4", .video), ("mp3", .audio),
        ("pdf", .documents), ("zip", .archives), ("swift", .code),
        ("app", .apps), ("dmg", .diskImages), ("vmdk", .diskImages),
        ("yml", .code), ("pages", .documents), ("", .other), ("forestroute-unknown", .other),
    ])
    func categorizesKnownAndUnknownExtensions(extension ext: String, category: FileTypeCategory) {
        #expect(FileTypeCategory.classify(fileExtension: ext) == category)
    }

    @Test func aggregatesNestedFilesCaseInsensitivelyUsingAllocatedBytes() throws {
        let root = folder("/fixture", [
            file("/fixture/photo.JPG", 30),
            folder("/fixture/backup.zip", [
                file("/fixture/backup.zip/photo.jpg", 20),
                file("/fixture/backup.zip/poster.png", 10),
            ]),
            file("/fixture/.hidden", 15),
            file("/fixture/notes.md", 25),
        ])

        let result = try FileTypeBreakdown.aggregate(root)
        let images = try #require(result.categories.first { $0.id == .category(.images) })
        let jpeg = try #require(result.extensions.first { $0.id == .fileExtension("jpg") })
        let extensionless = try #require(result.extensions.first { $0.id == .fileExtension("") })

        #expect(result.categories.map(\.allocatedSize).reduce(0, +) == root.allocatedSize)
        #expect(result.extensions.map(\.fileCount).reduce(0, +) == root.fileCount)
        #expect(images.allocatedSize == 60)
        #expect(images.fileCount == 3)
        #expect(images.fraction == 0.6)
        #expect(jpeg.allocatedSize == 50)
        #expect(jpeg.fileCount == 2)
        #expect(jpeg.fraction == 0.5)
        #expect(extensionless.category == .other)
        #expect(extensionless.allocatedSize == 15)
    }

    @Test func bundlesAreCountedOnceAndLargestItemsPreserveTheirScanPaths() throws {
        let small = file("/fixture/images/small.jpg", 15)
        let large = file("/fixture/images/large.png", 40)
        let imagesFolder = folder("/fixture/images", [small, large])
        let bundle = folder("/fixture/Editor.app", [
            file("/fixture/Editor.app/icon.png", 200),
            file("/fixture/Editor.app/help.pdf", 100),
        ])
        let diskImage = folder("/fixture/Archive.sparsebundle", [
            file("/fixture/Archive.sparsebundle/band", 60),
        ])
        let root = folder("/fixture", [bundle, imagesFolder, diskImage])
        let result = try FileTypeBreakdown.aggregate(root)
        let riskContext = DeleteRiskContext(homeDirectoryURL: URL(fileURLWithPath: "/fixture"))

        let apps = try #require(result.categories.first { $0.category == .apps })
        #expect(apps.allocatedSize == 300)
        #expect(apps.fileCount == 2)
        #expect(result.categories.first { $0.category == .diskImages }?.allocatedSize == 60)
        #expect(result.extensions.count == 4)

        let images = try result.largest(in: root, matching: .category(.images), limit: 2, riskContext: riskContext)
        #expect(images.map(\.id) == [large.id, small.id])
        #expect(images.first?.nodePath == [root.id, imagesFolder.id, large.id])

        let pngs = try result.largest(in: root, matching: .fileExtension("png"), limit: 1, riskContext: riskContext)
        #expect(pngs.map(\.id) == [large.id])

        let bundles = try result.largest(in: root, matching: .category(.apps), limit: 1, riskContext: riskContext)
        #expect(bundles.first?.nodePath == [root.id, bundle.id])
        #expect(bundles.first?.riskLevel == .caution)
    }

    @Test func limitsChartToFifteenExtensionsInSizeOrder() throws {
        let files = (1...20).map { index in
            file("/fixture/file.fr-test-\(index)", Int64(index))
        }
        let root = folder("/fixture", files)
        let result = try FileTypeBreakdown.aggregate(root)

        #expect(result.extensions.count == 20)
        #expect(result.topExtensions.map(\.allocatedSize) == Array((6...20).reversed()).map(Int64.init))
    }

    @Test func supportsEmptyAndZeroAllocatedScans() throws {
        let empty = try FileTypeBreakdown.aggregate(folder("/fixture", []))
        #expect(empty.categories.isEmpty)
        #expect(empty.extensions.isEmpty)

        let sparse = try FileTypeBreakdown.aggregate(folder("/fixture", [file("/fixture/data.txt", 0)]))
        #expect(sparse.extensions.first?.fraction == 0)
        #expect(sparse.extensions.first?.fileCount == 1)
        #expect(sparse.topExtensions.first?.allocatedSize == 0)
    }

    private func file(_ path: String, _ allocated: Int64) -> DiskNode {
        DiskNode(url: URL(fileURLWithPath: path), isDirectory: false, logicalSize: 1024, allocatedSize: allocated)
    }

    private func folder(_ path: String, _ children: [DiskNode]) -> DiskNode {
        DiskNode(url: URL(fileURLWithPath: path), isDirectory: true, children: children)
    }
}
