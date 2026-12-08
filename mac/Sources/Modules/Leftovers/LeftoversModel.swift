import Combine
import Foundation

@MainActor
final class LeftoversModel: ObservableObject {
    @Published private(set) var result: LeftoverScanResult?
    @Published private(set) var progress: LeftoverScanner.Progress?
    @Published private(set) var isScanning = false
    @Published var errorMessage: String?

    private var scan: Task<Void, Never>?
    private(set) var snapshotID: UUID?

    func startOrStopScan() {
        if isScanning {
            scan?.cancel()
            return
        }
        isScanning = true
        progress = .installedApps
        scan = Task { [weak self] in
            defer {
                self?.progress = nil
                self?.isScanning = false
                self?.scan = nil
            }
            do {
                let result = try await LeftoverScanner().scan { @MainActor [weak self] update in
                    self?.progress = update
                }
                try Task.checkCancellation()
                self?.snapshotID = UUID()
                self?.result = result
            } catch is CancellationError {
                // Keep the last completed scan visible after Stop.
            } catch {
                self?.errorMessage = error.localizedDescription
            }
        }
    }

    func moveToTrash(_ items: [SizedLeftover], snapshot: UUID, confirmation: TrashConfirmation) {
        guard !isScanning, snapshotID == snapshot, var result else { return }
        let currentURLs = Set(result.groups.flatMap { $0.members.map(\.id) })
        guard items.allSatisfy({ currentURLs.contains($0.id) }) else { return }

        func disallowedRisk(for item: SizedLeftover) -> DeleteRisk? {
            let risk = Self.liveRisk(for: item)
            return confirmation.permits(risk.level) ? nil : risk
        }

        // Check the whole selection before moving anything, then recheck each item before Trash.
        for item in items {
            if let risk = disallowedRisk(for: item) {
                errorMessage = Self.reviewMessage(for: item, risk: risk)
                return
            }
        }
        var trashed: Set<URL> = []
        var failures: [String] = []
        for item in items {
            if let risk = disallowedRisk(for: item) {
                failures.append(Self.reviewMessage(for: item, risk: risk))
                continue
            }
            do {
                try FileManager.default.trashItem(at: item.id, resultingItemURL: nil)
                trashed.insert(item.id)
            } catch {
                failures.append("\(item.id.path)\n\(error.localizedDescription)")
            }
        }
        for index in result.groups.indices {
            result.groups[index].members.removeAll { trashed.contains($0.id) }
        }
        result.groups.removeAll { $0.members.isEmpty }
        result.groups.sort { $0.bytes == $1.bytes ? $0.id < $1.id : $0.bytes > $1.bytes }
        self.result = result
        if !failures.isEmpty {
            errorMessage = failures.joined(separator: "\n\n")
        }
    }

    static func liveRisk(for item: SizedLeftover) -> DeleteRisk {
        LocalDeleteRisk.current(for: item.id, isDirectory: item.candidate.isDirectory)
    }

    private static func reviewMessage(for item: SizedLeftover, risk: DeleteRisk) -> String {
        "Review \(item.id.path) again. \(risk.level.title) — \(risk.reason)"
    }
}
