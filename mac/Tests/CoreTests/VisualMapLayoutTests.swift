import Foundation
import Testing
@testable import ForestRoute

struct VisualMapLayoutTests {
    @Test(arguments: [CGSize(width: 320, height: 160), CGSize(width: 72, height: 410), CGSize(width: 128, height: 128)])
    func treemapPartitionsBoundsWithProportionalAreas(size: CGSize) throws {
        let weights = [31.0, 23, 17, 14, 8, 5, 2]
        let bounds = CGRect(origin: CGPoint(x: 17, y: 23), size: size)
        let area = bounds.width * bounds.height
        let rects = SquarifiedTreemap.layout(weights: weights, in: bounds)
        try #require(rects.count == weights.count)
        for (index, rect) in rects.enumerated() {
            #expect(rect.width > 0 && rect.height > 0)
            #expect(bounds.insetBy(dx: -0.000_001, dy: -0.000_001).contains(rect))
            #expect(abs(rect.width * rect.height / area - weights[index] / 100) < 0.000_001)
            for other in rects.dropFirst(index + 1) {
                let intersection = rect.intersection(other)
                #expect(intersection.isNull || intersection.width * intersection.height < 0.000_001)
            }
        }
    }

    @Test func treemapSquarifiesEqualWeights() {
        let bounds = CGRect(x: 0, y: 0, width: 100, height: 100)
        let rects = SquarifiedTreemap.layout(weights: [1, 1, 1, 1], in: bounds)
        #expect(rects.count == 4)
        #expect(rects.allSatisfy { $0.size == CGSize(width: 50, height: 50) })
        #expect(SquarifiedTreemap.layout(weights: [], in: bounds).isEmpty)
        #expect(SquarifiedTreemap.layout(weights: [1], in: .zero).isEmpty)
    }

    @Test(arguments: [SunburstLayout.circle, 1.25...4.75])
    func sunburstAnglesFillParentProportionally(parent: ClosedRange<Double>) throws {
        let weights = [6.0, 0, 3, 1]
        let angles = SunburstLayout.angles(weights: weights, in: parent)
        try #require(angles.count == weights.count)
        #expect(angles.first?.lowerBound == parent.lowerBound)
        #expect(angles.last?.upperBound == parent.upperBound)
        let sweep = parent.upperBound - parent.lowerBound
        for (index, angle) in angles.enumerated() {
            #expect(abs((angle.upperBound - angle.lowerBound) / sweep - weights[index] / 10) < 0.000_001)
            if index > 0 {
                #expect(angle.lowerBound == angles[index - 1].upperBound)
            }
        }
        #expect(SunburstLayout.angles(weights: [0], in: parent).isEmpty)
    }

    @Test(arguments: VisualMapMode.allCases)
    func layoutsKeepScanIdentityAndZoomToSurvivingFolder(mode: VisualMapMode) throws {
        let file = DiskNode(url: URL(filePath: "/Fixture/Project/main.swift"), isDirectory: false, allocatedSize: 70)
        let folder = DiskNode(url: URL(filePath: "/Fixture/Project"), isDirectory: true, allocatedSize: 10, children: [file])
        let photo = DiskNode(url: URL(filePath: "/Fixture/photo.png"), isDirectory: false, allocatedSize: 20)
        let root = DiskNode(url: URL(filePath: "/Fixture"), isDirectory: true, allocatedSize: 5, children: [folder, photo])
        let size = CGSize(width: 600, height: 480)
        let layout = try VisualMapLayout.build(root: root, path: [], mode: mode, size: size)
        #expect(layout.regions.filter { $0.depth == 0 }.map(\.item.bytes).reduce(0, +) == 105)
        let code = try #require(layout.regions.first { $0.item.node?.id == file.id })
        #expect(code.depth == 1)
        let metadata = try #require(layout.regions.first { $0.item.node == nil && $0.depth == 1 })
        #expect(metadata.item.aggregateFolderURL == folder.url)
        #expect(code.item.category == .code)
        #expect(code.item.path == [root.id, folder.id, file.id])
        #expect(layout.regions.first { $0.item.node?.id == photo.id }?.item.category == .images)

        let point: CGPoint
        switch code.shape {
        case .rectangle(let rect):
            point = CGPoint(x: rect.midX, y: rect.midY)
        case .sector(let center, let radii, let angles):
            let radius = (radii.lowerBound + radii.upperBound) / 2
            let angle = (angles.lowerBound + angles.upperBound) / 2 - .pi / 2
            point = CGPoint(x: center.x + cos(angle) * radius, y: center.y + sin(angle) * radius)
            let folderRegion = try #require(layout.regions.first { $0.item.node?.id == folder.id })
            if case .sector(_, let parentRadii, let parentAngles) = folderRegion.shape {
                #expect(parentRadii.upperBound == radii.lowerBound)
                #expect(parentAngles.lowerBound <= angles.lowerBound)
                #expect(parentAngles.upperBound >= angles.upperBound)
            } else {
                Issue.record("Expected a sector for the parent folder")
            }
        }
        #expect(layout.region(at: point)?.item.node?.id == file.id)

        let zoomed = try VisualMapLayout.build(root: root, path: [root.id, folder.id, UUID()], mode: mode, size: size)
        #expect(zoomed.folders.map(\.id) == [root.id, folder.id])
        #expect(zoomed.regions.map(\.item.name) == ["main.swift", "Folder itself"])
    }

    @Test(arguments: VisualMapMode.allCases)
    func smallAndExcessItemsAggregateWithoutLosingBytes(mode: VisualMapMode) throws {
        let children = [
            DiskNode(url: URL(filePath: "/Fixture/main.swift"), isDirectory: false, logicalSize: 10_000),
        ] + (0..<300).map { index in
            DiskNode(url: URL(filePath: "/Fixture/small-\(index).txt"), isDirectory: false, logicalSize: 1)
        }
        let root = DiskNode(url: URL(filePath: "/Fixture"), isDirectory: true, children: children)
        let layout = try VisualMapLayout.build(root: root, path: [], mode: mode, size: CGSize(width: 100, height: 100))
        #expect(layout.usesLogicalSize)
        #expect(layout.regions.map(\.item.name) == ["main.swift", "Other"])
        #expect(layout.regions.map(\.item.bytes) == [10_000, 300])
        #expect(layout.regions.last?.item.node == nil)
    }

    @Test(arguments: VisualMapMode.allCases)
    func denseTreesStayWithinTheRenderingBudget(mode: VisualMapMode) throws {
        let folders = (0..<40).map { folder in
            DiskNode(url: URL(filePath: "/Fixture/Folder-\(folder)"), isDirectory: true, children: (0..<50).map { file in
                DiskNode(url: URL(filePath: "/Fixture/Folder-\(folder)/item-\(file).txt"),
                         isDirectory: false, allocatedSize: 1)
            })
        }
        let root = DiskNode(url: URL(filePath: "/Fixture"), isDirectory: true, children: folders)
        let size = CGSize(width: 4000, height: 4000)
        let layout = try VisualMapLayout.build(root: root, path: [], mode: mode, size: size)
        #expect(layout.regions.count >= VisualMapLayout.regionLimit - 2)
        #expect(layout.regions.count <= VisualMapLayout.regionLimit)
        #expect(layout.regions.filter { $0.depth == 0 }.count == folders.count)
    }
}
