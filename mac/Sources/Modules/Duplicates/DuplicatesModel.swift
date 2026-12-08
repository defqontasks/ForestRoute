import Combine
import Foundation

@MainActor
final class DuplicatesModel: ObservableObject {
    @Published var minimumMB = 1
    @Published var includesPackageContents = false
    @Published private(set) var groups: [DuplicateGroup]?
    @Published private(set) var progress: DuplicateFinder.Progress?
    @Published var errorMessage: String?

    private var scan: Task<Void, Never>?
    private(set) var snapshotID = UUID()

    var selectedExtras: [DuplicateFile] {
        groups?.flatMap(\.selectedExtras) ?? []
    }

    func start(in root: DiskNode) {
        guard scan == nil, let minimumSize = Int64(exactly: minimumMB), minimumSize >= 0,
              minimumSize <= Int64.max / 1_000_000 else { return }
        let finder = DuplicateFinder(
            minimumSize: minimumSize * 1_000_000,
            includesPackageContents: includesPackageContents
        )
        progress = .collecting
        let snapshot = UUID()
        snapshotID = snapshot
        scan = Task(priority: .utility) { [weak self] in
            defer {
                if self?.snapshotID == snapshot {
                    self?.scan = nil
                    self?.progress = nil
                }
            }
            do {
                let result = try await finder.find(in: root) { @MainActor [weak self] update in
                    guard self?.snapshotID == snapshot, !Task.isCancelled else { return }
                    self?.progress = update
                }
                try Task.checkCancellation()
                guard self?.snapshotID == snapshot else { return }
                self?.groups = result
            } catch is CancellationError {
                // Keep the previous results when the user stops the search.
            } catch {
                guard self?.snapshotID == snapshot else { return }
                self?.errorMessage = error.localizedDescription
            }
        }
    }

    func stop() {
        scan?.cancel()
    }

    func reset() {
        stop()
        scan = nil
        snapshotID = UUID()
        progress = nil
        groups = nil
        errorMessage = nil
    }

    func keep(_ file: DuplicateFile, in group: DuplicateGroup.ID) {
        guard scan == nil, let index = groups?.firstIndex(where: { $0.id == group }) else { return }
        snapshotID = UUID()
        groups?[index].keep(file)
        groups?.sort(by: DuplicateGroup.wastesMore)
    }

    func select(_ file: DuplicateFile, in group: DuplicateGroup.ID, _ selected: Bool) {
        guard scan == nil, let index = groups?.firstIndex(where: { $0.id == group }) else { return }
        snapshotID = UUID()
        groups?[index].select(file, selected)
    }

    func moveSelectedToTrash(snapshot: UUID, confirmation: TrashConfirmation, context: AppContext) {
        guard snapshotID == snapshot, scan == nil, !context.isScanning, let groups else { return }
        let batches = groups.map { (keeper: $0.keeper, extras: $0.selectedExtras) }.filter { !$0.extras.isEmpty }
        var trashed: Set<URL> = []
        var failures: [String] = []
        for (keeper, extras) in batches {
            for file in extras {
                guard RegularFileVersion.read(at: keeper.url) == keeper.version else {
                    failures.append("The kept copy changed or is missing. Search again.\n\(keeper.url.path)")
                    break
                }
                do {
                    try context.moveToTrash(at: file.nodePath, confirmation: confirmation) { node in
                        guard node.url.path == file.url.path, RegularFileVersion.read(at: node.url) == file.version
                        else {
                            throw CocoaError(.fileWriteNoPermission, userInfo: [
                                NSLocalizedDescriptionKey: "This file changed or is missing. Search again.",
                            ])
                        }
                    }
                    trashed.insert(file.id)
                } catch {
                    failures.append("\(file.url.path)\n\(error.localizedDescription)")
                }
            }
        }
        if !trashed.isEmpty {
            self.groups = groups.compactMap { group in
                var updated = group
                updated.removeTrashed(trashed)
                return updated.files.count > 1 ? updated : nil
            }.sorted(by: DuplicateGroup.wastesMore)
        }
        if !failures.isEmpty { errorMessage = failures.joined(separator: "\n\n") }
    }
}
