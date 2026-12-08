import Foundation
import os

/// Coalesces directory listings and rebuilds only their paths to the published root.
final class ScanTreeReporter: Sendable {
    private struct Listing {
        let children: [DiskNode]
        let isAccessible: Bool
    }

    private struct Batch {
        var listings: [UUID: Listing] = [:]
        var dirty: Set<UUID> = []

        func applying(to node: DiskNode, revision: Int) -> DiskNode {
            guard dirty.contains(node.id) else { return node }
            let listing = listings[node.id]
            let children = (listing?.children ?? node.children).map { child in
                child.isDirectory ? applying(to: child, revision: revision) : child
            }
            return DiskNode(
                id: node.id, url: node.url, isDirectory: true, modifiedDate: node.modifiedDate,
                isAccessible: listing?.isAccessible ?? node.isAccessible, children: children,
                name: node.name, scanRevision: revision
            )
        }
    }

    private struct State {
        var root: DiskNode
        var pending = Batch()
        var skipped = 0
        var revision = 0
        var lastUpdate: ContinuousClock.Instant?
        var isPublishing = false

        mutating func takeUpdate() -> State? {
            guard !isPublishing, !pending.listings.isEmpty else { return nil }
            let now = ContinuousClock.now
            guard lastUpdate.map({ now - $0 >= .milliseconds(150) }) ?? true else { return nil }
            isPublishing = true
            lastUpdate = now
            revision += 1
            let update = self
            pending = Batch()
            return update
        }
    }

    private let state: OSAllocatedUnfairLock<State>
    private let onSnapshot: @Sendable (ScanSummary) async -> Void

    init(root: DiskNode, onSnapshot: @escaping @Sendable (ScanSummary) async -> Void) {
        state = OSAllocatedUnfairLock(initialState: State(root: root))
        self.onSnapshot = onSnapshot
    }

    func record(folderID: UUID, ancestors: [UUID], children: [DiskNode], isAccessible: Bool) async {
        let update = state.withLock { state -> State? in
            state.pending.listings[folderID] = Listing(children: children, isAccessible: isAccessible)
            state.pending.dirty.insert(folderID)
            for id in ancestors.reversed() {
                if !state.pending.dirty.insert(id).inserted { break }
            }
            if !isAccessible { state.skipped += 1 }

            return state.takeUpdate()
        }
        await publish(update)
    }

    func publishIfDue() async {
        await publish(state.withLock { $0.takeUpdate() })
    }

    private func publish(_ update: State?) async {
        guard let update else { return }

        let root = update.pending.applying(to: update.root, revision: update.revision)
        await onSnapshot(ScanSummary(root: root, skippedCount: update.skipped))
        state.withLock {
            $0.root = root
            $0.isPublishing = false
        }
    }
}
