import Darwin
import Foundation

/// Captures the identity and change stamps for a regular file without following a symlink.
struct RegularFileVersion: Equatable, Sendable {
    struct Identity: Hashable, Sendable {
        let device: dev_t
        let inode: ino_t
    }

    let identity: Identity
    let size: Int64
    private let modified: timespec
    private let changed: timespec

    init?(_ info: stat) {
        guard info.st_mode & S_IFMT == S_IFREG, info.st_size > 0 else { return nil }
        identity = Identity(device: info.st_dev, inode: info.st_ino)
        size = info.st_size
        modified = info.st_mtimespec
        changed = info.st_ctimespec
    }

    static func read(at url: URL) -> Self? {
        var info = stat()
        guard lstat(url.path, &info) == 0 else { return nil }
        return Self(info)
    }

    static func == (lhs: Self, rhs: Self) -> Bool {
        lhs.identity == rhs.identity && lhs.size == rhs.size
            && lhs.modified.tv_sec == rhs.modified.tv_sec && lhs.modified.tv_nsec == rhs.modified.tv_nsec
            && lhs.changed.tv_sec == rhs.changed.tv_sec && lhs.changed.tv_nsec == rhs.changed.tv_nsec
    }
}
