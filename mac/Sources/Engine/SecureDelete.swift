import Darwin
import Foundation

enum SecureDelete {
    /// Overwrites regular files once before unlinking them. This cannot guarantee erasure on APFS, SSDs, snapshots, or backups.
    static func erase(_ url: URL) throws {
        let info = try DirectoryEntries.metadata(at: url.path)
        let type = info.st_mode & S_IFMT
        if type == S_IFDIR {
            let names = try FileManager.default.contentsOfDirectory(atPath: url.path)
            for name in names { try erase(url.appending(path: name)) }
            try FileManager.default.removeItem(at: url)
            return
        }
        guard type == S_IFREG else { throw POSIXError(.EINVAL) }
        let descriptor = open(url.path, O_WRONLY | O_NOFOLLOW | O_CLOEXEC)
        guard descriptor >= 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        defer { close(descriptor) }
        var zeroes = [UInt8](repeating: 0, count: 64 * 1024)
        var remaining = info.st_size
        while remaining > 0 {
            let wanted = Int(min(remaining, off_t(zeroes.count)))
            let written = zeroes.withUnsafeMutableBytes { write(descriptor, $0.baseAddress, wanted) }
            guard written > 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
            remaining -= off_t(written)
        }
        guard fsync(descriptor) == 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        try FileManager.default.removeItem(at: url)
    }
}
