import Darwin
import Foundation

enum FullDiskAccess: Equatable, Sendable {
    case available
    case likelyMissing
    case unknown

    static func detect(
        home: URL = FileManager.default.homeDirectoryForCurrentUser,
        readDirectory: (URL) throws -> Void = readProtectedDirectory
    ) -> Self {
        var denied = false
        for path in ["Library/Mail", "Library/Safari"] {
            do {
                try readDirectory(home.appendingPathComponent(path, isDirectory: true))
                return .available
            } catch let error as POSIXError where error.code == .EPERM || error.code == .EACCES {
                denied = true
            } catch {
                // A missing or otherwise unreadable probe gives no evidence about FDA.
            }
        }
        return denied ? .likelyMissing : .unknown
    }

    private static func readProtectedDirectory(_ url: URL) throws {
        guard let directory = opendir(url.path) else {
            throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO)
        }
        defer { closedir(directory) }
        errno = 0
        if readdir(directory) == nil, errno != 0 {
            throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO)
        }
    }
}
