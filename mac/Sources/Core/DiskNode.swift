import Foundation

struct DiskNode: Identifiable, Sendable {
    private enum Location: Sendable {
        case url(URL)
        case cachedParent(String)
    }

    let id: UUID
    private let location: Location
    var url: URL {
        switch location {
        case .url(let url): url
        case .cachedParent(let path):
            URL(filePath: DirectoryEntries.childPath(path, name),
                directoryHint: isDirectory ? .isDirectory : .notDirectory)
        }
    }
    let name: String
    let isDirectory: Bool
    private(set) var logicalSize: Int64
    private(set) var allocatedSize: Int64
    private(set) var fileCount: Int
    private(set) var folderCount: Int
    let modifiedDate: Date?
    let changeDate: Date?
    let inode: UInt64
    let isAccessible: Bool
    let hasExcludedPlaceholders: Bool
    private(set) var skippedFolderCount: Int
    let treeGeneration: Int
    let scanRevision: Int
    private(set) var children: [DiskNode]

    /// The input sizes describe this entry alone. Stored sizes include descendants.
    /// A file counts itself, and a directory counts its descendant files and folders.
    init(
        id: UUID = UUID(),
        url: URL? = nil,
        isDirectory: Bool,
        logicalSize: Int64 = 0,
        allocatedSize: Int64 = 0,
        modifiedDate: Date? = nil,
        changeDate: Date? = nil,
        inode: UInt64 = 0,
        isAccessible: Bool = true,
        hasExcludedPlaceholders: Bool = false,
        children: [DiskNode] = [],
        name: String? = nil,
        scanRevision: Int = 0,
        treeGeneration: Int = 0,
        cachedParentPath: String? = nil,
        childrenAreSorted: Bool = false
    ) {
        precondition(isDirectory || children.isEmpty, "Only directories can have children")

        self.id = id
        if let cachedParentPath, let name {
            location = .cachedParent(cachedParentPath)
            self.name = name
        } else if let url {
            location = .url(url)
            self.name = name ?? url.lastPathComponent
        } else {
            preconditionFailure("A node needs a URL or a cached parent path and name")
        }
        self.isDirectory = isDirectory
        self.modifiedDate = modifiedDate
        self.changeDate = changeDate
        self.inode = inode
        self.isAccessible = isAccessible
        self.hasExcludedPlaceholders = hasExcludedPlaceholders
        self.scanRevision = scanRevision
        self.treeGeneration = treeGeneration

        var totalLogicalSize = logicalSize
        var totalAllocatedSize = allocatedSize
        var totalFiles = isDirectory ? 0 : 1
        var totalFolders = 0
        var totalSkipped = isDirectory && !isAccessible ? 1 : 0
        for child in children {
            totalLogicalSize += child.logicalSize
            totalAllocatedSize += child.allocatedSize
            totalSkipped += child.skippedFolderCount
            totalFiles += child.fileCount
            totalFolders += child.folderCount + (child.isDirectory ? 1 : 0)
        }

        self.logicalSize = totalLogicalSize
        self.allocatedSize = totalAllocatedSize
        self.fileCount = totalFiles
        self.folderCount = totalFolders
        self.skippedFolderCount = totalSkipped
        // Live snapshots keep listing order so the outline can reuse its child indexes.
        self.children = scanRevision == 0 && !childrenAreSorted
            ? children.sorted { $0.displaySize > $1.displaySize } : children
    }

    /// Returns a fraction in 0...1 using allocated bytes, with logical bytes as a fallback.
    func percentOfParent(_ parentSize: Int64) -> Double {
        PercentFormatter.fraction(for: displaySize, of: parentSize)
    }

    func node(at path: ArraySlice<UUID>) -> DiskNode? {
        guard let childID = path.first else { return self }
        return children.first { $0.id == childID }?.node(at: path.dropFirst())
    }

    /// Keeps the original scan totals while pruning the display hierarchy.
    func matchingTree(_ query: String) throws -> DiskNode? {
        guard !query.isEmpty else { return self }
        try Task.checkCancellation()
        var matches: [DiskNode] = []
        for child in children {
            if let match = try child.matchingTree(query) {
                matches.append(match)
            }
        }
        guard !matches.isEmpty || name.range(of: query, options: .caseInsensitive) != nil else { return nil }
        var filtered = self
        filtered.children = matches
        return filtered
    }

    func removingDescendant(at path: ArraySlice<UUID>) -> DiskNode? {
        guard let childID = path.first, let index = children.firstIndex(where: { $0.id == childID }) else {
            return nil
        }

        let child = children[index]
        var updated = self
        if path.count == 1 {
            updated.skippedFolderCount -= child.skippedFolderCount
            updated.children.remove(at: index)
            updated.logicalSize -= child.logicalSize
            updated.allocatedSize -= child.allocatedSize
            updated.fileCount -= child.fileCount
            updated.folderCount -= child.folderCount + (child.isDirectory ? 1 : 0)
        } else {
            guard let updatedChild = child.removingDescendant(at: path.dropFirst()) else { return nil }
            updated.children[index] = updatedChild
            updated.skippedFolderCount -= child.skippedFolderCount - updatedChild.skippedFolderCount
            updated.logicalSize -= child.logicalSize - updatedChild.logicalSize
            updated.allocatedSize -= child.allocatedSize - updatedChild.allocatedSize
            updated.fileCount -= child.fileCount - updatedChild.fileCount
            updated.folderCount -= child.folderCount - updatedChild.folderCount
            updated.children.sort { $0.displaySize > $1.displaySize }
        }
        return updated
    }

    private var displaySize: Int64 {
        allocatedSize > 0 ? allocatedSize : logicalSize
    }
}
