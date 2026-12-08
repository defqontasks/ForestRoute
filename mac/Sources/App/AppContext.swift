import Combine
import Foundation

@MainActor
final class AppContext: ObservableObject {
    @Published var selectedModuleID: String? = ModuleRegistry.defaultModuleID
    @Published var selectedRootURL: URL? {
        didSet {
            guard selectedRootURL != oldValue else { return }
            cancelScan()
            duplicates.reset()
            scanProgressStore.latest = nil
            scanError = nil
            scanResults.replaceCompletedScan(with: nil)
        }
    }
    let scanProgressStore = ScanProgressStore()
    var scanProgress: ScanProgress? { scanProgressStore.latest }
    @Published private(set) var scanError: String?
    @Published private(set) var fullDiskAccess: FullDiskAccess
    let scanResults = ScanResultsStore()
    let leftovers = LeftoversModel()
    let quickCleanups = QuickCleanupsModel()
    let privacy = PrivacyModel()
    let duplicates = DuplicatesModel()
    let vault = VaultModel()

    @Published private var activeScan: (id: UUID, task: Task<ScanSummary?, any Error>)?

    @Published private(set) var isRefreshingCached = false

    private let detectFullDiskAccess: @Sendable () -> FullDiskAccess

    init(detectFullDiskAccess: @escaping @Sendable () -> FullDiskAccess = { FullDiskAccess.detect() }) {
        self.detectFullDiskAccess = detectFullDiskAccess
        fullDiskAccess = detectFullDiskAccess()
    }

    var isScanning: Bool { activeScan != nil }
    var requiresFullDiskAccess: Bool { fullDiskAccess == .likelyMissing }

    func refreshFullDiskAccess() async {
        fullDiskAccess = await Task.detached(priority: .utility, operation: detectFullDiskAccess).value
    }

    func openRoot(_ url: URL) {
        selectedRootURL = url
        Task { [weak self] in
            guard let self, self.selectedRootURL == url, !self.isScanning else { return }
            _ = try? await self.scanSelectedRoot(cachedOnly: true)
        }
    }

    /// Starts a scan for the current selection and shares its preview and completed result.
    @discardableResult
    func scanSelectedRoot(cachedOnly: Bool = false) async throws -> DiskNode? {
        try Task.checkCancellation()
        try requireFullDiskAccess()
        guard let rootURL = selectedRootURL else { return nil }
        cancelScan()
        scanProgressStore.latest = nil
        scanError = nil
        let id = UUID()

        let task = Task {
            try await CachedScan(exclusions: .current()).scan(rootURL: rootURL, cachedOnly: cachedOnly) { @MainActor [weak self] cached in
                guard let self, self.activeScan?.id == id, !Task.isCancelled else { return }
                self.isRefreshingCached = true
                self.scanResults.replacePreview(with: cached)
            } onSnapshot: { @MainActor [weak self] snapshot in
                guard let self, self.activeScan?.id == id, !Task.isCancelled else { return }
                self.scanResults.replacePreview(with: snapshot)
            } onProgress: { @MainActor [weak self] progress in
                guard let self, self.activeScan?.id == id, !Task.isCancelled else { return }
                self.scanProgressStore.latest = progress
            }
        }
        activeScan = (id, task)
        defer {
            if activeScan?.id == id {
                activeScan = nil
                isRefreshingCached = false
                scanResults.replacePreview(with: nil)
            }
        }

        do {
            let summary = try await withTaskCancellationHandler {
                try await task.value
            } onCancel: {
                task.cancel()
            }
            try Task.checkCancellation()
            guard activeScan?.id == id else { throw CancellationError() }
            guard let summary else { return nil }
            scanResults.replaceCompletedScan(with: summary)
            return summary.root
        } catch {
            if activeScan?.id == id, !(error is CancellationError) {
                scanError = error.localizedDescription
            }
            throw error
        }
    }

    func cancelScan() {
        activeScan?.task.cancel()
        activeScan = nil
        isRefreshingCached = false
        scanResults.replacePreview(with: nil)
    }

    func moveToTrash(
        at path: [UUID], confirmation: TrashConfirmation, validate: (DiskNode) throws -> Void = { _ in }
    ) throws {
        try requireFullDiskAccess()
        guard !isScanning, let summary = scanResults.summary, path.first == summary.root.id,
              let node = summary.root.node(at: path.dropFirst()) else {
            throw CocoaError(.fileNoSuchFile)
        }

        let risk = LocalDeleteRisk.current(for: node)
        guard confirmation.permits(risk.level) else {
            throw CocoaError(.fileWriteNoPermission, userInfo: [
                NSLocalizedDescriptionKey: "Review this item again. \(risk.level.title) — \(risk.reason)",
            ])
        }
        try validate(node)
        try FileManager.default.trashItem(at: node.url, resultingItemURL: nil)
        if let root = summary.root.removingDescendant(at: path.dropFirst()) {
            let skippedCount = summary.skippedCount > 0
                ? summary.skippedCount - node.skippedFolderCount
                : 0
            scanResults.replaceSummary(with: ScanSummary(root: root, skippedCount: skippedCount, snapshot: summary.snapshot))
        } else {
            selectedRootURL = nil
        }
    }

    private func requireFullDiskAccess() throws {
        guard !requiresFullDiskAccess else {
            scanError = "Full Disk Access is required before ForestRoute can scan or clean protected folders."
            throw CocoaError(.fileReadNoPermission)
        }
    }
}
