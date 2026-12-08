import Combine
import Foundation

@MainActor
final class PrivacyModel: ObservableObject {
    @Published private(set) var result: PrivacyCleanupScan?
    @Published private(set) var isScanning = false
    @Published private(set) var isWorking = false
    @Published var selection: Set<URL> = []
    @Published var errorMessage: String?
    private let home = LocalDeleteRisk.context.homeDirectoryURL
    private var scanTask: Task<PrivacyCleanupScan, any Error>?
    private(set) var snapshotID: UUID?

    var selectedItems: [PrivacyCleanupItem] { result?.items.filter { selection.contains($0.id) } ?? [] }

    func refresh() {
        if isScanning { scanTask?.cancel(); return }
        guard !isWorking else { return }
        isScanning = true
        let worker = Task.detached(priority: .utility) { try PrivacyCleanupScanner(home: self.home).scan() }
        scanTask = worker
        Task {
            defer { self.scanTask = nil; self.isScanning = false }
            do {
                self.result = try await worker.value
                self.selection.removeAll()
                self.snapshotID = UUID()
            } catch is CancellationError {} catch { self.errorMessage = error.localizedDescription }
        }
    }

    func moveToTrash(_ items: [PrivacyCleanupItem], snapshot: UUID, confirmation: TrashConfirmation) {
        perform(items, snapshot: snapshot, requires: confirmation) { item in
            try FileManager.default.trashItem(at: item.url, resultingItemURL: nil)
        }
    }

    func secureDelete(_ items: [PrivacyCleanupItem], snapshot: UUID) {
        perform(items, snapshot: snapshot, requires: .acknowledgedDanger) { item in try SecureDelete.erase(item.url) }
    }

    private func perform(_ items: [PrivacyCleanupItem], snapshot: UUID, requires confirmation: TrashConfirmation,
                         action: @escaping @Sendable (PrivacyCleanupItem) throws -> Void) {
        guard !isScanning, !isWorking, snapshotID == snapshot, !items.isEmpty,
              items.allSatisfy({ confirmation.permits($0.risk.level) }) else { return }
        isWorking = true
        let scanner = PrivacyCleanupScanner(home: home)
        Task {
            let outcome = await Task.detached(priority: .userInitiated) {
                var completed: Set<URL> = [], failures: [String] = []
                for item in items {
                    do { try scanner.validate(item); try action(item); completed.insert(item.id) }
                    catch { failures.append("\(item.url.path)\n\(error.localizedDescription)") }
                }
                return (completed, failures)
            }.value
            self.isWorking = false
            if !outcome.0.isEmpty { self.refresh() }
            if !outcome.1.isEmpty { self.errorMessage = outcome.1.joined(separator: "\n\n") }
        }
    }
}
