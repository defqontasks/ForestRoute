import Darwin
import Foundation

/// Identifies the entry reviewed in the preview, including its type and change timestamp.
struct CleanupItemVersion: Equatable, Sendable {
    private let identity: RegularFileVersion.Identity
    private let mode: mode_t
    private let changedSeconds: Int
    private let changedNanoseconds: Int

    init(_ info: stat) {
        identity = .init(device: info.st_dev, inode: info.st_ino)
        mode = info.st_mode
        changedSeconds = info.st_ctimespec.tv_sec
        changedNanoseconds = info.st_ctimespec.tv_nsec
    }
}
