import Foundation

enum ScanExport {
    static func csv(_ root: DiskNode?) -> String {
        var output = "path,name,isDirectory,logicalBytes,allocatedBytes,itemCount\r\n"
        guard let root else { return output }
        var pending = [root]
        while let node = pending.popLast() {
            let row = Row(node)
            output += "\(quote(row.path)),\(quote(row.name)),\(row.isDirectory),"
            output += "\(row.logicalBytes),\(row.allocatedBytes),\(row.itemCount)\r\n"
            pending.append(contentsOf: node.children.reversed())
        }
        return output
    }

    static func json(_ root: DiskNode?) throws -> Data {
        try JSONEncoder().encode(root.map(Tree.init))
    }

    private static func quote(_ value: String) -> String {
        guard value.utf8.contains(where: { $0 == 34 || $0 == 44 || $0 == 10 || $0 == 13 }) else { return value }
        return "\"" + value.replacingOccurrences(of: "\"", with: "\"\"") + "\""
    }

    private struct Row: Encodable {
        let path: String
        let name: String
        let isDirectory: Bool
        let logicalBytes: Int64
        let allocatedBytes: Int64
        let itemCount: Int

        init(_ node: DiskNode) {
            path = node.url.path
            name = node.name
            isDirectory = node.isDirectory
            logicalBytes = node.logicalSize
            allocatedBytes = node.allocatedSize
            itemCount = node.fileCount + node.folderCount
        }
    }

    private struct Tree: Encodable {
        let node: DiskNode

        init(_ node: DiskNode) {
            self.node = node
        }

        private enum CodingKeys: String, CodingKey {
            case children
        }

        func encode(to encoder: any Encoder) throws {
            try Row(node).encode(to: encoder)
            var container = encoder.container(keyedBy: CodingKeys.self)
            var children = container.nestedUnkeyedContainer(forKey: .children)
            for child in node.children {
                try children.encode(Tree(child))
            }
        }
    }
}
