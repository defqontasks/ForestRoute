import Foundation

struct ScanSummary: Sendable {
    let id = UUID()
    let root: DiskNode
    /// Directories whose contents could not be fully read.
    let skippedCount: Int
    var directoriesRelisted = 0
    var snapshot: ScanSnapshot?
}
