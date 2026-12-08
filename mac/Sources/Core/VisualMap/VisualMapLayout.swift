import Foundation

enum VisualMapMode: String, CaseIterable, Sendable {
    case treemap = "Treemap"
    case sunburst = "Sunburst"
}

struct VisualMapLayout: Sendable {
    struct Region: Sendable {
        let item: Item
        let depth: Int
        let shape: Shape
    }

    struct Item: Sendable {
        let name: String
        let bytes: Int64
        let node: DiskNode?
        let path: [UUID]
        let category: FileTypeCategory?
        let aggregateFolderURL: URL?
    }

    enum Shape: Sendable {
        case rectangle(CGRect)
        case sector(center: CGPoint, radii: ClosedRange<Double>, angles: ClosedRange<Double>)

        func contains(_ point: CGPoint) -> Bool {
            switch self {
            case .rectangle(let rect):
                return rect.contains(point)
            case .sector(let center, let radii, let angles):
                let x = point.x - center.x
                let y = point.y - center.y
                guard radii.contains(hypot(x, y)) else { return false }
                let angle = atan2(y, x) + .pi / 2
                return angles.contains(angle < 0 ? angle + 2 * .pi : angle)
            }
        }
    }

    static let depthLimit = 3
    static let regionLimit = 768

    let regions: [Region]
    let folders: [DiskNode]
    let usesLogicalSize: Bool

    func region(at point: CGPoint) -> Region? {
        // Nested treemap rectangles draw over their parent. Its header stays clickable.
        regions.reversed().first { $0.shape.contains(point) }
    }

    static func build(root: DiskNode, path: [UUID], mode: VisualMapMode, size: CGSize) throws -> Self {
        var folders = [root]
        if path.first == root.id {
            for id in path.dropFirst() {
                try Task.checkCancellation()
                guard let child = folders.last?.children.first(where: { $0.id == id }), child.isDirectory else { break }
                folders.append(child)
            }
        }
        let folder = folders[folders.count - 1]
        let useLogical = root.allocatedSize == 0
        let bounds = CGRect(origin: .zero, size: size)
        var builder = Builder(usesLogicalSize: useLogical)
        if bounds.width >= 2, bounds.height >= 2 {
            switch mode {
            case .treemap:
                try builder.treemap(folder, path: folders.map(\.id), in: bounds, depth: 0)
            case .sunburst:
                let radius = min(bounds.width, bounds.height) / 2
                try builder.sunburst(folder, path: folders.map(\.id),
                                      center: CGPoint(x: bounds.midX, y: bounds.midY),
                                      ringWidth: radius / Double(depthLimit), angles: SunburstLayout.circle, depth: 0)
            }
        }
        return Self(regions: builder.regions, folders: folders, usesLogicalSize: useLogical)
    }

    private struct Entry {
        let node: DiskNode?
        let name: String
        let bytes: Int64
    }

    private struct Builder {
        static let siblingLimit = 64
        let usesLogicalSize: Bool
        var remaining = VisualMapLayout.regionLimit
        var regions: [Region] = []
        var categories: [String: FileTypeCategory] = [:]
        var bundleChecks: [String: Bool] = [:]

        func bytes(_ node: DiskNode) -> Int64 {
            usesLogicalSize ? node.logicalSize : node.allocatedSize
        }

        func entries(_ folder: DiskNode, limit: Int) throws -> [Entry] {
            var sorted: [Int] = []
            var childBytes: Int64 = 0
            var otherBytes: Int64 = 0
            // Keep only the largest siblings. DiskNode ordering can mix logical and allocated sizes.
            for (index, child) in folder.children.enumerated() {
                if index.isMultiple(of: 256) { try Task.checkCancellation() }
                let weight = bytes(child)
                guard weight > 0 else { continue }
                childBytes += weight
                if sorted.count < limit || weight > bytes(folder.children[sorted[limit - 1]]) {
                    let position = sorted.partitionIndex { weight > bytes(folder.children[$0]) }
                    sorted.insert(index, at: position)
                    if sorted.count > limit, let dropped = sorted.popLast() {
                        otherBytes += bytes(folder.children[dropped])
                    }
                } else {
                    otherBytes += weight
                }
            }
            var entries = sorted.map { index in
                let child = folder.children[index]
                return Entry(node: child, name: child.name, bytes: bytes(child))
            }
            // Scan directory totals include the directory entry's own size.
            let ownBytes = bytes(folder) - childBytes
            if ownBytes > 0 {
                entries.append(Entry(node: nil, name: "Folder itself", bytes: ownBytes))
            }
            if otherBytes > 0 {
                entries.append(Entry(node: nil, name: "Other", bytes: otherBytes))
            }
            return entries.sorted { $0.bytes > $1.bytes }
        }

        mutating func item(_ entry: Entry, in folder: DiskNode, under path: [UUID]) -> Item {
            guard let node = entry.node else {
                return Item(name: entry.name, bytes: entry.bytes, node: nil, path: path, category: nil,
                            aggregateFolderURL: folder.url)
            }
            let ext = FileTypeCategory.fileExtension(of: node)
            let isBundle = node.isDirectory && (bundleChecks[ext] ?? FileTypeCategory.isBundle(fileExtension: ext))
            if node.isDirectory { bundleChecks[ext] = isBundle }
            let category: FileTypeCategory?
            if !node.isDirectory || isBundle {
                let classification = categories[ext] ?? FileTypeCategory.classify(fileExtension: ext)
                categories[ext] = classification
                category = classification
            } else {
                category = nil
            }
            return Item(name: entry.name, bytes: entry.bytes, node: node, path: path + [node.id], category: category,
                        aggregateFolderURL: nil)
        }

        mutating func treemap(_ folder: DiskNode, path: [UUID], in bounds: CGRect, depth: Int) throws {
            guard depth < VisualMapLayout.depthLimit, remaining >= 3 else { return }
            var entries = try entries(folder, limit: min(Self.siblingLimit, remaining - 2))
            var rects = SquarifiedTreemap.layout(weights: entries.map { Double($0.bytes) }, in: bounds)
            while let combined = aggregate(entries, fits: rects.map { min($0.width, $0.height) >= 2 }) {
                entries = combined
                rects = SquarifiedTreemap.layout(weights: entries.map { Double($0.bytes) }, in: bounds)
            }
            let added = zip(entries, rects).map { entry, rect in
                Region(item: item(entry, in: folder, under: path), depth: depth, shape: .rectangle(rect))
            }
            regions.append(contentsOf: added)
            remaining -= added.count
            for region in added {
                guard remaining >= 3, let child = region.item.node, !child.children.isEmpty,
                      case .rectangle(let rect) = region.shape, rect.width >= 32, rect.height >= 32 else { continue }
                let interior = CGRect(x: rect.minX + 2, y: rect.minY + 18,
                                      width: rect.width - 4, height: rect.height - 20)
                try treemap(child, path: region.item.path, in: interior, depth: depth + 1)
            }
        }

        mutating func sunburst(_ folder: DiskNode, path: [UUID], center: CGPoint, ringWidth: Double,
                               angles parent: ClosedRange<Double>, depth: Int) throws {
            guard depth < VisualMapLayout.depthLimit, remaining >= 3, ringWidth >= 2 else { return }
            let radii = (Double(depth) * ringWidth)...(Double(depth + 1) * ringWidth)
            var entries = try entries(folder, limit: min(Self.siblingLimit, remaining - 2))
            var angles = SunburstLayout.angles(weights: entries.map { Double($0.bytes) }, in: parent)
            while let combined = aggregate(entries, fits: angles.map {
                ($0.upperBound - $0.lowerBound) * radii.upperBound >= 2
            }) {
                entries = combined
                angles = SunburstLayout.angles(weights: entries.map { Double($0.bytes) }, in: parent)
            }
            let added = zip(entries, angles).map { entry, angle in
                Region(item: item(entry, in: folder, under: path), depth: depth,
                       shape: .sector(center: center, radii: radii, angles: angle))
            }
            regions.append(contentsOf: added)
            remaining -= added.count
            for region in added {
                guard remaining >= 3, let child = region.item.node, !child.children.isEmpty,
                      case .sector(_, _, let angle) = region.shape,
                      (angle.upperBound - angle.lowerBound) * radii.upperBound >= 2 else { continue }
                try sunburst(child, path: region.item.path, center: center, ringWidth: ringWidth,
                             angles: angle, depth: depth + 1)
            }
        }

        private func aggregate(_ entries: [Entry], fits: [Bool]) -> [Entry]? {
            var kept: [Entry] = []
            var otherBytes: Int64 = 0
            var changed = false
            for (index, entry) in entries.enumerated() {
                let isOther = entry.node == nil && entry.name == "Other"
                if isOther || !fits.indices.contains(index) || !fits[index] {
                    otherBytes += entry.bytes
                    changed = changed || !isOther
                } else {
                    kept.append(entry)
                }
            }
            guard changed else { return nil }
            kept.append(Entry(node: nil, name: "Other", bytes: otherBytes))
            return kept.sorted { $0.bytes > $1.bytes }
        }
    }
}

private extension Array {
    /// Binary insertion in a partitioned array.
    func partitionIndex(where belongsInSecondPartition: (Element) -> Bool) -> Int {
        var lower = 0
        var upper = count
        while lower < upper {
            let middle = (lower + upper) / 2
            if belongsInSecondPartition(self[middle]) {
                upper = middle
            } else {
                lower = middle + 1
            }
        }
        return lower
    }
}
