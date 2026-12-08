import Foundation

struct SkippedLeftoverLocation: Sendable, Hashable {
    let url: URL
    let reason: String
    let permissionDenied: Bool

    static func readFailure(at url: URL, error: any Error) -> Self? {
        let nsError = error as NSError
        if nsError.domain == NSCocoaErrorDomain,
           [CocoaError.fileNoSuchFile.rawValue, CocoaError.fileReadNoSuchFile.rawValue].contains(nsError.code) {
            return nil
        }
        if let posix = error as? POSIXError, posix.code == .ENOENT { return nil }
        return Self(url: url, reason: error.localizedDescription, permissionDenied: DirectoryEntries.isPermissionError(error))
    }
}

struct SizedLeftover: Sendable, Identifiable {
    let candidate: LeftoverCandidate
    let bytes: Int64
    let sizeIsIncomplete: Bool
    var id: URL { candidate.url }
}

struct SizedLeftoverGroup: Sendable, Identifiable {
    let group: LeftoverGroup
    var members: [SizedLeftover]
    var id: String { group.id }
    var bytes: Int64 { members.reduce(0) { $0 + $1.bytes } }
}

struct LeftoverScanResult: Sendable {
    var groups: [SizedLeftoverGroup]
    let skippedLocations: [SkippedLeftoverLocation]
}
