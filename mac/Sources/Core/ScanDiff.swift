import Foundation

struct ScanDiff: Sendable {
    struct FolderChange: Identifiable, Sendable {
        enum Kind: String, Sendable {
            case added = "Added"
            case removed = "Removed"
            case grew = "Grew"
            case shrank = "Shrank"
        }

        let path: String
        let kind: Kind
        let delta: Int64
        var id: Data { Data(path.utf8) }
    }

    struct NewFile: Identifiable, Sendable {
        let path: String
        let size: Int64
        var id: Data { Data(path.utf8) }
    }

    static let largeFileMinimum: Int64 = 100_000_000

    let before: Int64
    let after: Int64
    let folders: [FolderChange]
    let newLargeFiles: [NewFile]
    let addedFileCount: Int
    let removedFileCount: Int

    var delta: Int64 { after - before }

    /// Match entries by relative path and type. Folder sizes include all descendants.
    static func compare(
        before: DiskNode, after: DiskNode, largeFileMinimum: Int64 = Self.largeFileMinimum
    ) throws -> Self {
        var folders: [FolderChange] = []
        var newLargeFiles: [NewFile] = []
        var addedFileCount = 0
        var removedFileCount = 0

        func visit(_ previous: DiskNode?, _ current: DiskNode?, parent: String, isRoot: Bool = false) throws {
            try Task.checkCancellation()
            if let previous, let current, previous.isDirectory != current.isDirectory {
                try visit(previous, nil, parent: parent)
                try visit(nil, current, parent: parent)
                return
            }
            guard let node = current ?? previous else { return }

            func relativePath() -> String { parent.isEmpty ? node.name : parent + "/" + node.name }

            if !node.isDirectory {
                if previous == nil {
                    addedFileCount += 1
                    if node.allocatedSize >= largeFileMinimum {
                        newLargeFiles.append(NewFile(path: relativePath(), size: node.allocatedSize))
                    }
                } else if current == nil {
                    removedFileCount += 1
                }
                return
            }

            let path = isRoot ? "" : relativePath()
            let delta = (current?.allocatedSize ?? 0) - (previous?.allocatedSize ?? 0)
            if !isRoot, previous == nil || current == nil || delta != 0 {
                let kind: FolderChange.Kind = if previous == nil { .added }
                    else if current == nil { .removed }
                    else { delta > 0 ? .grew : .shrank }
                folders.append(FolderChange(path: path, kind: kind, delta: delta))
            }

            guard let previous, let current else {
                for child in node.children {
                    try visit(previous == nil ? nil : child, current == nil ? nil : child, parent: path)
                }
                return
            }
            var oldChildren: [Data: DiskNode] = [:]
            oldChildren.reserveCapacity(previous.children.count)
            for child in previous.children {
                try Task.checkCancellation()
                oldChildren[Data(child.name.utf8)] = child
            }
            for child in current.children {
                try visit(oldChildren.removeValue(forKey: Data(child.name.utf8)), child, parent: path)
            }
            for child in oldChildren.values {
                try visit(child, nil, parent: path)
            }
        }

        try visit(before, after, parent: "", isRoot: true)
        folders.sort {
            if $0.delta.magnitude != $1.delta.magnitude { return $0.delta.magnitude > $1.delta.magnitude }
            return $0.path.utf8.lexicographicallyPrecedes($1.path.utf8)
        }
        newLargeFiles.sort {
            if $0.size != $1.size { return $0.size > $1.size }
            return $0.path.utf8.lexicographicallyPrecedes($1.path.utf8)
        }
        return Self(before: before.allocatedSize, after: after.allocatedSize, folders: folders,
                    newLargeFiles: newLargeFiles, addedFileCount: addedFileCount, removedFileCount: removedFileCount)
    }
}
