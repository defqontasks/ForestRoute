import Foundation

enum OldFiles {
    static func find(
        in root: DiskNode,
        criteria: OldFileCriteria,
        versionAt: (URL) -> RegularFileVersion? = RegularFileVersion.read(at:),
        lastUseAt: (URL) -> FileLastUse? = LocalFileLastUse.read(at:),
        riskAt: (URL) -> DeleteRisk
    ) throws -> [OldFile] {
        var matches: [OldFile] = []
        var ancestors: [UUID] = []

        func visit(_ node: DiskNode) throws {
            try Task.checkCancellation()
            guard node.logicalSize >= criteria.minimumBytes else { return }
            ancestors.append(node.id)
            defer { ancestors.removeLast() }

            if node.isDirectory {
                for child in node.children {
                    try visit(child)
                }
                return
            }

            autoreleasepool {
                let url = node.url
                guard let version = versionAt(url), version.size >= criteria.minimumBytes,
                      let lastUse = lastUseAt(url), criteria.includes(size: version.size, lastUse: lastUse)
                else { return }
                matches.append(OldFile(
                    node: node, nodePath: ancestors, url: url, version: version,
                    lastUse: lastUse, risk: riskAt(url)
                ))
            }
        }

        try visit(root)
        return try matches.sorted {
            try Task.checkCancellation()
            return $0.size == $1.size ? $0.lastUse.date < $1.lastUse.date : $0.size > $1.size
        }
    }
}
