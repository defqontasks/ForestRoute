import Combine
import Foundation

@MainActor
final class QuickCleanupsModel: ObservableObject {
    @Published private(set) var result: QuickCleanupScan?
    @Published private(set) var isScanning = false
    @Published private(set) var isMoving = false
    @Published var selection: Set<URL> = []
    @Published var errorMessage: String?

    private let home = LocalDeleteRisk.context.homeDirectoryURL
    private var scanTask: Task<QuickCleanupScan, any Error>?
    private(set) var snapshotID: UUID?

    var trashURL: URL { QuickCleanupScanner(home: home).trashURL }
    var selectedItems: [QuickCleanupCandidate] {
        result?.candidates.filter { selection.contains($0.id) } ?? []
    }

    func startOrStopScan() {
        if isScanning {
            scanTask?.cancel()
            return
        }
        guard !isMoving else { return }
        isScanning = true
        let scanner = QuickCleanupScanner(home: home)
        let worker = Task.detached(priority: .utility) { try scanner.scan(classify: LocalDeleteRisk.current) }
        scanTask = worker
        Task {
            defer {
                scanTask = nil
                isScanning = false
            }
            do {
                let preview = try await worker.value
                guard !worker.isCancelled else { return }
                result = preview
                selection.removeAll()
                snapshotID = UUID()
            } catch is CancellationError {
                // Keep the last completed preview.
            } catch {
                errorMessage = error.localizedDescription
            }
        }
    }

    func moveToTrash(_ items: [QuickCleanupCandidate], snapshot: UUID, confirmation: TrashConfirmation) {
        guard !isScanning, !isMoving, snapshotID == snapshot, !items.isEmpty,
              items.allSatisfy({ confirmation.permits($0.risk.level) }) else { return }
        isMoving = true
        let scanner = QuickCleanupScanner(home: home)
        Task {
            let (moved, failures) = await Task.detached(priority: .userInitiated) {
                var moved: Set<URL> = []
                var failures: [String] = []
                for item in items {
                    do {
                        try scanner.validateForTrash(item, confirmation: confirmation, classify: LocalDeleteRisk.current)
                        try FileManager.default.trashItem(at: item.url, resultingItemURL: nil)
                        moved.insert(item.id)
                    } catch {
                        failures.append("\(item.url.path)\n\(error.localizedDescription)")
                    }
                }
                return (moved, failures)
            }.value
            isMoving = false
            if !moved.isEmpty {
                result?.candidates.removeAll { moved.contains($0.id) }
                selection.subtract(moved)
                snapshotID = UUID()
                startOrStopScan()
            }
            if !failures.isEmpty {
                errorMessage = failures.joined(separator: "\n\n")
            }
        }
    }
}
