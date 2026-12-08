import Foundation

struct DiskBreadcrumb: Identifiable, Equatable {
    let id: UUID
    let title: String
    let path: [UUID]

    static func folders(in root: DiskNode, along path: [UUID]) -> [DiskBreadcrumb] {
        var node = root
        var ids = [root.id]
        var crumbs = [breadcrumb(for: root, path: ids)]
        guard path.first == root.id else { return crumbs }
        for id in path.dropFirst() {
            guard let folder = node.children.first(where: { $0.id == id && $0.isDirectory }) else { break }
            node = folder
            ids.append(id)
            crumbs.append(breadcrumb(for: node, path: ids))
        }
        return crumbs
    }

    private static func breadcrumb(for node: DiskNode, path: [UUID]) -> DiskBreadcrumb {
        DiskBreadcrumb(id: node.id, title: node.name.isEmpty ? node.url.path : node.name, path: path)
    }
}
