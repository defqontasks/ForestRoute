import Darwin
import Foundation

/// Reads the directory and the metadata needed by the scanner in batches.
enum DirectoryEntries {
    typealias PathDecision = (String) -> ScanPathPolicy.Decision

    struct Entry {
        let name: String
        let isDirectory: Bool
        let modifiedDate: Date
        let changeDate: Date
        let flags: UInt32
        let isRegular: Bool
        let logicalSize: Int64
        let allocatedSize: Int64
        let device: dev_t
        let inode: ino_t
        let needsPermission: Bool

        init(name: String, metadata: stat, url: URL) {
            let type = metadata.st_mode & S_IFMT
            let sizes = type == S_IFDIR || type == S_IFLNK
                ? nil
                : try? url.resourceValues(forKeys: [.fileSizeKey, .fileAllocatedSizeKey, .totalFileAllocatedSizeKey])
            self.init(
                name: name, isDirectory: type == S_IFDIR, mtime: metadata.st_mtimespec,
                ctime: metadata.st_ctimespec, flags: metadata.st_flags, isRegular: type == S_IFREG,
                logicalSize: sizes?.fileSize.map(Int64.init) ?? metadata.st_size,
                allocatedSize: (sizes?.totalFileAllocatedSize ?? sizes?.fileAllocatedSize).map(Int64.init)
                    ?? Int64(metadata.st_blocks) * 512,
                device: metadata.st_dev, inode: metadata.st_ino
            )
        }

        init(
            name: String, isDirectory: Bool, mtime: timespec, ctime: timespec,
            flags: UInt32, isRegular: Bool = false,
            logicalSize: Int64 = 0, allocatedSize: Int64 = 0, device: dev_t = 0, inode: ino_t = 0,
            needsPermission: Bool = false
        ) {
            self.name = name
            self.isDirectory = isDirectory
            modifiedDate = DirectoryEntries.date(mtime)
            changeDate = DirectoryEntries.date(ctime)
            self.flags = flags
            self.isRegular = isRegular
            self.logicalSize = logicalSize
            self.allocatedSize = allocatedSize
            self.device = device
            self.inode = inode
            self.needsPermission = needsPermission
        }

        static func permissionSkipped(_ name: String) -> Entry {
            Entry(name: name, isDirectory: true, mtime: timespec(), ctime: timespec(), flags: 0,
                  needsPermission: true)
        }
    }

    struct Listing {
        var entries: [Entry] = []
        var isAccessible = true
    }

    static func read(path: String, decision: PathDecision = { _ in .scan }) throws -> Listing {
        do {
            return try readBulk(path: path, decision: decision)
        } catch let error as POSIXError where [.ENOTSUP, .ENOSYS, .EINVAL].contains(error.code) {
            // Some filesystems cannot supply the requested bulk attributes.
            let url = URL(filePath: path, directoryHint: .isDirectory)
            let names = try FileManager.default.contentsOfDirectory(atPath: path)
            var listing = Listing()
            for name in names {
                try Task.checkCancellation()
                let child = childPath(path, name)
                switch decision(child) {
                case .exclude: continue
                case .needsPermission:
                    listing.entries.append(.permissionSkipped(name))
                    continue
                case .scan: break
                }
                do {
                    listing.entries.append(try Entry(name: name, metadata: metadata(at: child),
                                                     url: url.appendingPathComponent(name)))
                } catch {
                    if isPermissionError(error) { listing.isAccessible = false }
                }
            }
            return listing
        }
    }

    /// Batch directory metadata without requesting file sizes or probing files individually.
    static func readSubdirectories(path: String, decision: PathDecision = { _ in .scan }) throws -> [String: Entry] {
        let listing = try readBulk(path: path, directoriesOnly: true, decision: decision)
        return Dictionary(listing.entries.map { ($0.name, $0) }, uniquingKeysWith: { first, _ in first })
    }

    static func date(_ timestamp: timespec) -> Date {
        Date(timeIntervalSince1970: Double(timestamp.tv_sec) + Double(timestamp.tv_nsec) / 1e9)
    }

    static func childPath(_ parent: String, _ name: String) -> String {
        parent == "/" ? "/" + name : parent + "/" + name
    }

    static func metadata(at path: String) throws -> stat {
        var metadata = stat()
        guard lstat(path, &metadata) == 0 else { throw posixError() }
        return metadata
    }

    static func isPermissionError(_ error: any Error) -> Bool {
        let error = error as NSError
        if error.domain == NSPOSIXErrorDomain {
            return error.code == Int(EACCES) || error.code == Int(EPERM)
        }
        return error.domain == NSCocoaErrorDomain && error.code == CocoaError.fileReadNoPermission.rawValue
    }

    private static func posixError() -> POSIXError {
        POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO)
    }

    private static let common: UInt32 = UInt32(ATTR_CMN_NAME | ATTR_CMN_OBJTYPE | ATTR_CMN_MODTIME | ATTR_CMN_CHGTIME | ATTR_CMN_FLAGS)
    private static let identity: UInt32 = UInt32(ATTR_CMN_DEVID | ATTR_CMN_FILEID)
    private static let fileSizes: UInt32 = UInt32(ATTR_FILE_ALLOCSIZE | ATTR_FILE_DATALENGTH)

    private static func readBulk(
        path: String, directoriesOnly: Bool = false, decision: PathDecision
    ) throws -> Listing {
        var fd: Int32
        repeat {
            try Task.checkCancellation()
            fd = open(path, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC)
        } while fd == -1 && errno == EINTR
        guard fd != -1 else { throw posixError() }
        defer { close(fd) }
        var attrs = attrlist()
        attrs.bitmapcount = UInt16(ATTR_BIT_MAP_COUNT)
        attrs.commonattr = common | ATTR_CMN_RETURNED_ATTRS | UInt32(ATTR_CMN_ERROR)
        attrs.commonattr |= identity
        attrs.dirattr = UInt32(ATTR_DIR_MOUNTSTATUS)
        if !directoriesOnly { attrs.fileattr = fileSizes }

        // A fixed buffer bounds memory regardless of the number of entries per directory.
        let capacity = 16 * 1024
        let buffer = UnsafeMutableRawPointer.allocate(byteCount: capacity, alignment: 8)
        defer { buffer.deallocate() }
        var listing = Listing()
        while true {
            try Task.checkCancellation()
            let count = getattrlistbulk(fd, &attrs, buffer, capacity, 0)
            if count == 0 { return listing }
            if count < 0 {
                if errno == EINTR { continue }
                throw posixError()
            }

            var offset = 0
            for _ in 0..<count {
                try Task.checkCancellation()
                guard offset <= capacity - 4 else { throw POSIXError(.EINVAL) }
                let record = UnsafeRawPointer(buffer + offset)
                let length = Int(record.loadUnaligned(as: UInt32.self))
                guard length >= 36, length <= capacity - offset else { throw POSIXError(.EINVAL) }
                offset += length
                if let entry = try decode(record, length: length, path: path, directoriesOnly: directoriesOnly,
                                          decision: decision, isAccessible: &listing.isAccessible) {
                    listing.entries.append(entry)
                }
            }
        }
    }

    private static func decode(
        _ record: UnsafeRawPointer, length: Int, path: String, directoriesOnly: Bool,
        decision: PathDecision, isAccessible: inout Bool
    ) throws -> Entry? {
        // Darwin packs fields at 4-byte alignment. Returned masks and per-entry errno come first.
        let returned = record.loadUnaligned(fromByteOffset: 4, as: attribute_set_t.self)
        let hasError = returned.commonattr & UInt32(ATTR_CMN_ERROR) != 0
        let error = hasError ? record.loadUnaligned(fromByteOffset: 24, as: UInt32.self) : 0
        let referenceOffset = hasError ? 28 : 24
        let nameRef = record.loadUnaligned(fromByteOffset: referenceOffset, as: attrreference_t.self)
        let fixedOffset = referenceOffset + 8
        let typeOffset = fixedOffset + 4
        let nameOffset = referenceOffset + Int(nameRef.attr_dataoffset)
        let nameLength = Int(nameRef.attr_length)
        guard returned.commonattr & UInt32(ATTR_CMN_NAME) != 0,
              nameOffset >= fixedOffset, nameLength > 1, nameOffset <= length - nameLength,
              record.load(fromByteOffset: nameOffset + nameLength - 1, as: UInt8.self) == 0,
              let name = String(validatingCString: (record + nameOffset).assumingMemoryBound(to: CChar.self))
        else { throw POSIXError(.EINVAL) }

        let child = childPath(path, name)
        switch decision(child) {
        case .exclude: return nil
        case .needsPermission: return .permissionSkipped(name)
        case .scan: break
        }
        if directoriesOnly {
            let required = UInt32(ATTR_CMN_DEVID | ATTR_CMN_OBJTYPE)
            guard error == 0, returned.commonattr & required == required, length >= typeOffset + 4 else {
                throw POSIXError(.EINVAL)
            }
            guard record.loadUnaligned(fromByteOffset: typeOffset, as: UInt32.self) == VDIR.rawValue else {
                return nil
            }
        }

        let required = common | identity
        let flagsOffset = typeOffset + 36
        let typeSpecificOffset = flagsOffset + 12
        if error == 0, returned.commonattr & required == required, nameOffset >= typeSpecificOffset {
            let type = record.loadUnaligned(fromByteOffset: typeOffset, as: UInt32.self)
            let mtime = record.loadUnaligned(fromByteOffset: typeOffset + 4, as: timespec.self)
            let ctime = record.loadUnaligned(fromByteOffset: typeOffset + 20, as: timespec.self)
            let flags = record.loadUnaligned(fromByteOffset: flagsOffset, as: UInt32.self)
            if type == VREG.rawValue, returned.fileattr & fileSizes == fileSizes, nameOffset >= typeSpecificOffset + 16 {
                return Entry(
                    name: name, isDirectory: false, mtime: mtime, ctime: ctime, flags: flags, isRegular: true,
                    logicalSize: record.loadUnaligned(fromByteOffset: typeSpecificOffset + 8, as: Int64.self),
                    allocatedSize: record.loadUnaligned(fromByteOffset: typeSpecificOffset, as: Int64.self)
                )
            }
            if type == VDIR.rawValue, returned.dirattr & UInt32(ATTR_DIR_MOUNTSTATUS) != 0,
               nameOffset >= typeSpecificOffset + 4 {
                let mountStatus = record.loadUnaligned(fromByteOffset: typeSpecificOffset, as: UInt32.self)
                // Bulk attributes describe the underlying entry for mounts and firmlinks.
                if flags & UInt32(SF_FIRMLINK) == 0, mountStatus & UInt32(DIR_MNTSTATUS_MNTPOINT) == 0 {
                    return Entry(
                        name: name, isDirectory: true, mtime: mtime, ctime: ctime, flags: flags,
                        device: record.loadUnaligned(fromByteOffset: fixedOffset, as: dev_t.self),
                        inode: record.loadUnaligned(fromByteOffset: flagsOffset + 4, as: ino_t.self)
                    )
                }
            }
        }

        // Preserve lstat behavior for symlinks, special entries, and missing bulk attributes.
        do {
            return try Entry(name: name, metadata: metadata(at: child), url: URL(filePath: child))
        } catch {
            if isPermissionError(error) { isAccessible = false }
            return nil
        }
    }
}
