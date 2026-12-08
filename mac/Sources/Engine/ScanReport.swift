import Foundation

struct ScanReport: Sendable {
    struct Comparison: Sendable {
        let baselineDate: Date
        let diff: ScanDiff
        let skippedFolders: Bool
    }

    static let rowLimit = 25

    let scan: ScanSummary
    let version: String
    let folders: [DiskNode]
    let files: [DiskNode]
    let fileTypes: [FileTypeRow]
    let leftovers: LeftoverScanResult?
    let comparison: Comparison?

    init(scan: ScanSummary, version: String, leftovers: LeftoverScanResult? = nil,
         comparison: Comparison? = nil) throws {
        self.scan = scan
        self.version = version
        self.leftovers = leftovers
        self.comparison = comparison
        folders = Array(scan.root.children.filter(\.isDirectory).sorted {
            if $0.allocatedSize != $1.allocatedSize { return $0.allocatedSize > $1.allocatedSize }
            return $0.name.utf8.lexicographicallyPrecedes($1.name.utf8)
        }.prefix(Self.rowLimit))
        files = try LargestFiles.nodes(in: scan.root, limit: Self.rowLimit)
        fileTypes = try FileTypeBreakdown.aggregate(scan.root).categories
    }

    static func compare(_ scan: ScanSummary, using cache: ScanCache) throws -> Comparison? {
        guard let snapshot = scan.snapshot else { return nil }
        let root = scan.root.url
        for baseline in try cache.history(root: root, before: snapshot) {
            guard let previous = try cache.load(root: root, exclusions: snapshot.exclusions,
                                                snapshotID: baseline.id)?.summary else { continue }
            return Comparison(
                baselineDate: baseline.date,
                diff: try ScanDiff.compare(before: previous.root, after: scan.root),
                skippedFolders: previous.skippedCount > 0 || scan.skippedCount > 0
            )
        }
        return nil
    }
}
