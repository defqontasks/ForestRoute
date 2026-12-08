import Combine

/// The last completed scan and an optional preview of the current scan.
@MainActor
final class ScanResultsStore: ObservableObject {
    @Published private(set) var summary: ScanSummary?
    @Published private(set) var completedScan: ScanSummary?
    @Published private(set) var preview: ScanSummary?

    var root: DiskNode? { summary?.root }
    var skippedCount: Int { summary?.skippedCount ?? 0 }

    func replaceCompletedScan(with summary: ScanSummary?) {
        completedScan = summary
        replaceSummary(with: summary)
    }

    func replaceSummary(with summary: ScanSummary?) {
        self.summary = summary
    }

    func replacePreview(with preview: ScanSummary?) {
        self.preview = preview
    }
}
