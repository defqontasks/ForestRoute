struct FileTypeBreakdown: Sendable {
    let categories: [FileTypeRow]
    let extensions: [FileTypeRow]
    let topExtensions: [FileTypeRow]
    private let classifications: [String: FileTypeCategory]
    private let bundleExtensions: Set<String>

    private struct Totals {
        var allocatedSize: Int64 = 0
        var fileCount = 0

        mutating func add(_ node: DiskNode) {
            allocatedSize += node.allocatedSize
            fileCount += node.fileCount
        }
    }

    static func aggregate(_ root: DiskNode) throws -> Self {
        var classifications: [String: FileTypeCategory] = [:]
        var bundleChecks: [String: Bool] = [:]
        var categories: [FileTypeCategory: Totals] = [:]
        var extensions: [String: Totals] = [:]

        func visit(_ node: DiskNode) throws {
            try Task.checkCancellation()
            let ext = FileTypeCategory.fileExtension(of: node)
            if node.isDirectory {
                let isBundle = bundleChecks[ext] ?? FileTypeCategory.isBundle(fileExtension: ext)
                bundleChecks[ext] = isBundle
                if !isBundle {
                    for child in node.children {
                        try visit(child)
                    }
                    return
                }
            }
            let category: FileTypeCategory
            if let cached = classifications[ext] {
                category = cached
            } else {
                category = FileTypeCategory.classify(fileExtension: ext)
                classifications[ext] = category
            }

            // Bundle sizes and file counts already include their contents.
            categories[category, default: Totals()].add(node)
            extensions[ext, default: Totals()].add(node)
        }

        func row(_ id: FileTypeGroup, category: FileTypeCategory, totals: Totals) -> FileTypeRow {
            FileTypeRow(
                id: id, category: category, allocatedSize: totals.allocatedSize, fileCount: totals.fileCount,
                fraction: PercentFormatter.fraction(for: totals.allocatedSize, of: root.allocatedSize)
            )
        }

        try visit(root)
        let categoryRows = FileTypeCategory.allCases.compactMap { category in
            categories[category].map { row(.category(category), category: category, totals: $0) }
        }
        let extensionRows = extensions.map { ext, totals in
            row(.fileExtension(ext), category: classifications[ext] ?? .other, totals: totals)
        }.sorted { lhs, rhs in
            if lhs.allocatedSize != rhs.allocatedSize { return lhs.allocatedSize > rhs.allocatedSize }
            return lhs.name < rhs.name
        }

        return Self(
            categories: categoryRows, extensions: extensionRows,
            topExtensions: Array(extensionRows.prefix(15)),
            classifications: classifications,
            bundleExtensions: Set(bundleChecks.keys.filter { bundleChecks[$0] == true })
        )
    }

    func largest(
        in root: DiskNode, matching group: FileTypeGroup, limit: Int, riskContext: DeleteRiskContext
    ) throws -> [LargestFile] {
        try LargestFiles.ranked(in: root, limit: limit, riskContext: riskContext, descendsInto: { node in
            let ext = FileTypeCategory.fileExtension(of: node)
            return !bundleExtensions.contains(ext)
        }, includes: { node in
            let ext = FileTypeCategory.fileExtension(of: node)
            switch group {
            case .category(let category): return classifications[ext] == category
            case .fileExtension(let selected): return ext == selected
            }
        })
    }
}
