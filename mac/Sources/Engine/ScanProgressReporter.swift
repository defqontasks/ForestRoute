import os

/// Workers merge local counters here. Only one worker can publish an update at a time.
final class ScanProgressReporter: Sendable {
    struct Counts {
        var items = 0
        var files = 0
        var bytes: Int64 = 0
    }

    private struct State {
        var counts = Counts()
        var path: String
        var lastUpdate = ContinuousClock.now
        var isPublishing = false

        var snapshot: ScanProgress {
            ScanProgress(itemsScanned: counts.items, filesScanned: counts.files, bytesFound: counts.bytes, currentPath: path)
        }
    }

    private let state: OSAllocatedUnfairLock<State>
    private let onProgress: @Sendable (ScanProgress) async -> Void

    init(rootPath: String, onProgress: @escaping @Sendable (ScanProgress) async -> Void) {
        state = OSAllocatedUnfairLock(initialState: State(path: rootPath))
        self.onProgress = onProgress
    }

    func start() async {
        await onProgress(state.withLock { $0.snapshot })
    }

    func add(_ counts: Counts, path: String) async {
        let snapshot = state.withLock { state -> ScanProgress? in
            state.counts.items += counts.items
            state.counts.files += counts.files
            state.counts.bytes += counts.bytes
            state.path = path
            let now = ContinuousClock.now
            guard !state.isPublishing, now - state.lastUpdate >= .milliseconds(150) else { return nil }
            state.lastUpdate = now
            state.isPublishing = true
            return state.snapshot
        }
        if let snapshot {
            await onProgress(snapshot)
            state.withLock { $0.isPublishing = false }
        }
    }

    func finish() async {
        await onProgress(state.withLock { $0.snapshot })
    }
}
