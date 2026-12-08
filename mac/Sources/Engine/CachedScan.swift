import Foundation

struct CachedScan: Sendable {
    var cache = ScanCache.standard
    var exclusions = ScanExclusions()
    var detector: (any ScanChangeDetecting)? = nil
    var refresher: (any ScanTreeRefreshing)? = nil

    func scan(
        rootURL: URL, cachedOnly: Bool = false, ignoreCache: Bool = false,
        onCached: @escaping @Sendable (ScanSummary) async -> Void = { _ in },
        onRefresh: @escaping @Sendable (String, String, Int) async -> Void = { _, _, _ in },
        onSnapshot: (@Sendable (ScanSummary) async -> Void)? = nil,
        onProgress: @escaping @Sendable (ScanProgress) async -> Void = { _ in }
    ) async throws -> ScanSummary? {
        let worker = Task.detached(priority: .userInitiated) {
            let start = ContinuousClock.now
            let root = rootURL.standardizedFileURL.resolvingSymlinksInPath()
            let previous = ignoreCache ? nil : try cache.load(root: root, exclusions: exclusions)
            if let previous {
                await onCached(previous.summary)
            } else if cachedOnly {
                return nil as ScanSummary?
            }
            try Task.checkCancellation()
            let detector = detector ?? FSEventChanges(ignoredDirectory: cache.directory.path, exclusions: exclusions)
            let checkpoint = detector.checkpoint(root: root)
            let scanner = DiskScanner(exclusions: exclusions, cacheDirectory: cache.directory.path)
            var summary: ScanSummary
            let mode: String
            let reason: String
            var savedCheckpoint = checkpoint
            if let previous {
                let decision = try detector.changes(root: root, since: previous.checkpoint, until: checkpoint)
                reason = decision.reason
                switch decision.changes {
                case .events: mode = "events"
                case .metadata:
                    mode = "metadata"
                    // A directory probe cannot certify that in-place file events were applied.
                    savedCheckpoint = previous.checkpoint
                case .full: mode = "full-fallback"
                }
                summary = try await (refresher ?? scanner).refresh(
                    rootURL: root, cached: previous.summary, changes: decision.changes, onProgress: onProgress
                )
            } else {
                mode = "full"
                reason = ignoreCache ? "cache_bypassed" : "cache_miss"
                summary = try await scanner.scanWithSummary(rootURL: root, onSnapshot: onSnapshot, onProgress: onProgress)
            }
            await onRefresh(mode, reason, summary.directoriesRelisted)
            try Task.checkCancellation()
            // A write failure should not hide a completed scan (e.g. a sandbox or a full disk).
            let elapsed = start.duration(to: .now).components
            summary.snapshot = ScanSnapshot(exclusions: exclusions, elapsedSeconds:
                Double(elapsed.seconds) + Double(elapsed.attoseconds) / 1e18)
            try? cache.save(ScanCache.Record(summary: summary, checkpoint: savedCheckpoint), root: root, exclusions: exclusions)
            try Task.checkCancellation()
            return summary
        }
        return try await withTaskCancellationHandler {
            try await worker.value
        } onCancel: {
            worker.cancel()
        }
    }
}
