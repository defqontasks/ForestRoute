import Foundation

// Preorder entries store names relative to their parent and derive folder totals on read.
struct ScanCacheWriter {
    var data = Data()

    mutating func integer<T: FixedWidthInteger>(_ value: T) {
        withUnsafeBytes(of: value.littleEndian) { data.append(contentsOf: $0) }
    }

    mutating func node(_ node: DiskNode, isRoot: Bool = false) throws {
        try Task.checkCancellation()
        let flags = (node.isDirectory ? 1 : 0) | (node.isAccessible ? 2 : 0) | (node.hasExcludedPlaceholders ? 4 : 0)
        integer(UInt8(flags))
        integer((node.modifiedDate?.timeIntervalSinceReferenceDate ?? .nan).bitPattern)
        integer((node.changeDate?.timeIntervalSinceReferenceDate ?? .nan).bitPattern)
        if !isRoot {
            integer(UInt16(node.name.utf8.count))
            data.append(contentsOf: node.name.utf8)
        }
        if node.isDirectory {
            integer(node.inode)
            integer(UInt32(node.children.count))
            for child in node.children { try self.node(child) }
        } else {
            integer(node.logicalSize)
            integer(node.allocatedSize)
        }
    }
}

struct ScanCacheReader {
    let bytes: UnsafeRawBufferPointer
    private let idPrefix = UUID().uuid
    private var offset = 0

    init(bytes: UnsafeRawBufferPointer) {
        self.bytes = bytes
    }

    var remaining: Int { bytes.count - offset }

    mutating func take(_ count: Int) throws -> UnsafeRawBufferPointer {
        guard count <= remaining else { throw CocoaError(.fileReadCorruptFile) }
        defer { offset += count }
        return UnsafeRawBufferPointer(rebasing: bytes[offset..<(offset + count)])
    }

    mutating func integer<T: FixedWidthInteger>(_ type: T.Type) throws -> T {
        let field = try take(MemoryLayout<T>.size)
        return T(littleEndian: field.loadUnaligned(as: type))
    }

    private mutating func date() throws -> Date? {
        let seconds = Double(bitPattern: try integer(UInt64.self))
        return seconds.isFinite ? Date(timeIntervalSinceReferenceDate: seconds) : nil
    }

    mutating func node(root: URL, depth: Int, parentPath: String? = nil) throws -> DiskNode {
        try Task.checkCancellation()
        guard depth <= 512 else { throw CocoaError(.fileReadCorruptFile) }
        let flags = try integer(UInt8.self)
        // The record offset is unique within the tree. A random prefix separates cache loads.
        let id = nodeID(at: offset)
        guard flags <= 7 else { throw CocoaError(.fileReadCorruptFile) }
        let isDirectory = flags & 1 != 0
        let accessible = flags & 2 != 0
        let modified = try date()
        let changed = try date()
        let name: String
        if parentPath != nil {
            let rawName = try take(Int(integer(UInt16.self)))
            let decoded: String?
            if #available(macOS 15, *) {
                decoded = String(validating: rawName, as: UTF8.self)
            } else {
                decoded = String(bytes: rawName, encoding: .utf8)
            }
            guard let decoded,
                  !decoded.isEmpty, decoded != ".", decoded != "..",
                  !rawName.contains(where: { $0 == 0 || $0 == 47 }) else { throw CocoaError(.fileReadCorruptFile) }
            name = decoded
        } else {
            name = root.lastPathComponent
        }
        if isDirectory {
            let inode = try integer(UInt64.self)
            let count = Int(try integer(UInt32.self))
            guard count <= remaining / 30 else { throw CocoaError(.fileReadCorruptFile) }
            var children: [DiskNode] = []
            children.reserveCapacity(count)
            let path = parentPath.map { DirectoryEntries.childPath($0, name) } ?? root.path
            var sizes: (logical: Int64, allocated: Int64) = (0, 0)
            for _ in 0..<count {
                let child = try node(root: root, depth: depth + 1, parentPath: path)
                let logical = sizes.logical.addingReportingOverflow(child.logicalSize)
                let allocated = sizes.allocated.addingReportingOverflow(child.allocatedSize)
                guard !logical.overflow, !allocated.overflow else { throw CocoaError(.fileReadCorruptFile) }
                sizes = (logical.partialValue, allocated.partialValue)
                children.append(child)
            }
            return DiskNode(id: id, url: parentPath == nil ? root : nil, isDirectory: true, modifiedDate: modified, changeDate: changed,
                            inode: inode, isAccessible: accessible, hasExcludedPlaceholders: flags & 4 != 0,
                            children: children, name: name, cachedParentPath: parentPath, childrenAreSorted: true)
        }
        let logical = try integer(Int64.self)
        let allocated = try integer(Int64.self)
        guard logical >= 0, allocated >= 0, parentPath != nil else { throw CocoaError(.fileReadCorruptFile) }
        return DiskNode(id: id, isDirectory: false, logicalSize: logical, allocatedSize: allocated,
                        modifiedDate: modified, changeDate: changed, isAccessible: accessible, name: name,
                        cachedParentPath: parentPath)
    }

    private func nodeID(at offset: Int) -> UUID {
        var value = idPrefix
        value.10 = UInt8(truncatingIfNeeded: offset >> 40)
        value.11 = UInt8(truncatingIfNeeded: offset >> 32)
        value.12 = UInt8(truncatingIfNeeded: offset >> 24)
        value.13 = UInt8(truncatingIfNeeded: offset >> 16)
        value.14 = UInt8(truncatingIfNeeded: offset >> 8)
        value.15 = UInt8(truncatingIfNeeded: offset)
        return UUID(uuid: value)
    }
}
