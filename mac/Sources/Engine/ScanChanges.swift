import Foundation

struct ScanCheckpoint: Codable, Equatable, Sendable {
    let eventID: UInt64
    let deviceUUID: String?
    var volumeRelative: Bool? = nil
}

enum ScanChanges: Sendable {
    case events(ChangedDirectories)
    case metadata
    case full
}

struct ScanChangeDecision: Sendable {
    let changes: ScanChanges
    let reason: String
}

/// Paths from the scan root to directories to relist. Intermediate nodes route the walk.
struct ChangedDirectories: Sendable {
    private(set) var relist = false
    private(set) var probeMetadata = false
    private(set) var rescanSubtree = false
    private(set) var children: [String: ChangedDirectories] = [:]

    mutating func insert(_ path: ArraySlice<String>, probeMetadata: Bool = false, rescanSubtree: Bool = false) {
        guard let name = path.first else {
            if rescanSubtree {
                self.rescanSubtree = true
            } else if probeMetadata {
                self.probeMetadata = true
            } else {
                relist = true
            }
            return
        }
        children[name, default: Self()].insert(path.dropFirst(), probeMetadata: probeMetadata, rescanSubtree: rescanSubtree)
    }
}

protocol ScanChangeDetecting: Sendable {
    func checkpoint(root: URL) -> ScanCheckpoint
    func changes(root: URL, since previous: ScanCheckpoint, until current: ScanCheckpoint) throws -> ScanChangeDecision
}

protocol ScanTreeRefreshing: Sendable {
    func refresh(
        rootURL: URL, cached: ScanSummary, changes: ScanChanges,
        onProgress: @escaping @Sendable (ScanProgress) async -> Void
    ) async throws -> ScanSummary
}
