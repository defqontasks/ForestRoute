import Darwin
import Foundation
import os

struct DiskScanner: ScanTreeRefreshing {
    var exclusions = ScanExclusions()
    var cacheDirectory: String? = nil
    var makePathPolicy: @Sendable (String) -> ScanPathPolicy = { path in
        ScanPathPolicy(rootPath: path, homePath: FileManager.default.homeDirectoryForCurrentUser.path,
                       firmlinks: ScanPathPolicy.systemFirmlinks)
    }
    var detectFullDiskAccess: @Sendable () -> FullDiskAccess = { FullDiskAccess.detect() }
    let workerCount = ScanWorkerCount.current

    func scan(
        rootURL: URL,
        onProgress: @escaping @Sendable (ScanProgress) async -> Void = { _ in }
    ) async throws -> DiskNode {
        try await scanWithSummary(rootURL: rootURL, onProgress: onProgress).root
    }

    func scanWithSummary(
        rootURL: URL,
        onSnapshot: (@Sendable (ScanSummary) async -> Void)? = nil,
        cached: ScanSummary? = nil,
        changes: ScanChanges = .full,
        onProgress: @escaping @Sendable (ScanProgress) async -> Void = { _ in }
    ) async throws -> ScanSummary {
        try Task.checkCancellation()
        let worker = Task.detached(priority: .utility) {
            let path = rootURL.standardizedFileURL.path
            let policy = makePathPolicy(path)
            let metadata: stat
            do {
                metadata = try DirectoryEntries.metadata(at: path)
            } catch where DirectoryEntries.isPermissionError(error) {
                let root = DiskNode(url: rootURL, isDirectory: true, isAccessible: false)
                return ScanSummary(root: root, skippedCount: 1)
            }
            guard metadata.st_mode & S_IFMT == S_IFDIR else { throw POSIXError(.ENOTDIR) }

            let mounts = rootURL.resolvingSymlinksInPath().path == "/" ? RootMounts(rootDevice: metadata.st_dev) : nil
            let entry = DirectoryEntries.Entry(name: rootURL.lastPathComponent, metadata: metadata, url: rootURL)
            let prior = cached?.root
            let root = DiskNode(
                id: prior?.id ?? UUID(), url: rootURL, isDirectory: true, modifiedDate: entry.modifiedDate,
                changeDate: entry.changeDate, inode: entry.inode, name: entry.name
            )
            if exclusions.excludesCloudLocation(path: path) {
                return ScanSummary(root: root, skippedCount: 1)
            }
            let reusable = prior?.inode == root.inode ? prior : nil
            let snapshots = onSnapshot.map { ScanTreeReporter(root: root, onSnapshot: $0) }
            let traversal = Traversal(
                policy: policy, mounts: mounts, exclusions: exclusions, cacheDirectory: cacheDirectory,
                workerCount: workerCount, snapshots: snapshots, detectFullDiskAccess: detectFullDiskAccess,
                onProgress: onProgress
            )
            let publisher = snapshots.map { reporter in
                Task {
                    // Publish queued listings even when the remaining workers are blocked on disk I/O.
                    while !Task.isCancelled {
                        try? await Task.sleep(for: .milliseconds(100))
                        guard !Task.isCancelled else { break }
                        await reporter.publishIfDue()
                    }
                }
            }
            defer { publisher?.cancel() }
            await traversal.progress.start()
            let result = try await traversal.scanDirectory(root, path: path, isRoot: true, cached: reusable, changes: changes)
            publisher?.cancel()
            await publisher?.value
            try Task.checkCancellation()
            await traversal.progress.finish()
            return ScanSummary(root: result, skippedCount: result.skippedFolderCount,
                               directoriesRelisted: traversal.relisted.withLock { $0 })
        }
        return try await withTaskCancellationHandler {
            let summary = try await worker.value
            try Task.checkCancellation()
            return summary
        } onCancel: {
            worker.cancel()
        }
    }

    private struct RootMounts: Sendable {
        let rootDevice: dev_t
        let dataDevice = (try? DirectoryEntries.metadata(at: ScanPathPolicy.systemVolumes + "/Data"))?.st_dev

        func excludes(_ entry: DirectoryEntries.Entry) -> Bool {
            entry.device != rootDevice && entry.device != dataDevice
        }
    }

    func refresh(
        rootURL: URL, cached: ScanSummary, changes: ScanChanges,
        onProgress: @escaping @Sendable (ScanProgress) async -> Void
    ) async throws -> ScanSummary {
        try await scanWithSummary(rootURL: rootURL, cached: cached, changes: changes, onProgress: onProgress)
    }

    private struct Traversal: Sendable {
        let policy: ScanPathPolicy
        let mounts: RootMounts?
        let detectFullDiskAccess: @Sendable () -> FullDiskAccess
        let access = OSAllocatedUnfairLock<FullDiskAccess?>(initialState: nil)
        let exclusions: ScanExclusions
        let cacheDirectory: String?
        let progress: ScanProgressReporter
        let snapshots: ScanTreeReporter?
        let slots: OSAllocatedUnfairLock<Int>
        let relisted = OSAllocatedUnfairLock(initialState: 0)

        init(policy: ScanPathPolicy, mounts: RootMounts?, exclusions: ScanExclusions, cacheDirectory: String?,
             workerCount: Int, snapshots: ScanTreeReporter?, detectFullDiskAccess: @escaping @Sendable () -> FullDiskAccess,
             onProgress: @escaping @Sendable (ScanProgress) async -> Void) {
            self.policy = policy
            self.mounts = mounts
            self.detectFullDiskAccess = detectFullDiskAccess
            self.exclusions = exclusions
            self.cacheDirectory = cacheDirectory
            self.snapshots = snapshots
            slots = OSAllocatedUnfairLock(initialState: workerCount - 1)
            progress = ScanProgressReporter(rootPath: policy.rootPath, onProgress: onProgress)
        }

        func scanDirectory(
            _ folder: DiskNode, path: String, ancestors: [UUID] = [], isRoot: Bool = false,
            cached: DiskNode? = nil, changes changesPlan: ScanChanges = .full
        ) async throws -> DiskNode {
            try Task.checkCancellation()
            let changes: ScanChanges
            let forceRelist: Bool
            if case .events(let routes) = changesPlan {
                forceRelist = routes.relist
                if routes.rescanSubtree {
                    changes = .full
                } else {
                    changes = routes.probeMetadata ? .metadata : changesPlan
                }
            } else {
                forceRelist = false
                changes = changesPlan
            }
            let reusable: DiskNode?
            let routes: ChangedDirectories?
            switch changes {
            case .full:
                reusable = nil
                routes = nil
            case .metadata:
                reusable = cached
                routes = nil
            case .events(let directories):
                reusable = cached
                routes = directories
            }
            if let reusable, let routes, !routes.relist, routes.children.isEmpty { return reusable }
            if let reusable, reusable.isAccessible,
               folder.modifiedDate == reusable.modifiedDate,
               routes == nil || folder.changeDate == reusable.changeDate,
               !forceRelist {
                if let routes {
                    // A topology change can be reported at a formerly unknown path.
                    if routes.children.keys.allSatisfy({ name in
                        reusable.children.contains { $0.isDirectory && $0.name == name }
                    }) {
                        return try await refreshChildren(reusable, path: path, routes: routes)
                    }
                } else {
                    // Probe cached directories only. In-place file writes require FSEvents.
                    return try await refreshChildren(reusable, path: path, routes: nil)
                }
            }

            let listing: DirectoryEntries.Listing
            relisted.withLock { $0 += 1 }
            do {
                listing = try DirectoryEntries.read(path: path, decision: pathDecision)
            } catch {
                try Task.checkCancellation()
                guard !isRoot || DirectoryEntries.isPermissionError(error) else { throw error }
                listing = DirectoryEntries.Listing(isAccessible: false)
            }

            if let reusable, !reusable.isAccessible, !listing.isAccessible,
               reusable.children.isEmpty, listing.entries.isEmpty,
               reusable.modifiedDate == folder.modifiedDate, reusable.changeDate == folder.changeDate {
                return reusable
            }

            var children: [DiskNode] = []
            var directories: [Int] = []
            var delta = ScanProgressReporter.Counts()
            var hasExcludedPlaceholders = false
            let priorFolders = reusable.map {
                Dictionary($0.children.lazy.filter(\.isDirectory).map { ($0.name, $0) }, uniquingKeysWith: { first, _ in first })
            }
            for child in listing.entries {
                try Task.checkCancellation()
                let childPath = DirectoryEntries.childPath(path, child.name)
                if exclusions.excludesPlaceholder(path: childPath, flags: child.flags, isRegular: child.isRegular) {
                    hasExcludedPlaceholders = true
                    continue
                }
                if child.isDirectory {
                    if childPath == cacheDirectory || exclusions.excludesDirectory(path: childPath, name: child.name) {
                        continue
                    }
                    if !child.needsPermission {
                        if mounts?.excludes(child) == true && !policy.isFirmlink(childPath) { continue }
                        directories.append(children.count)
                    }
                    let url = URL(filePath: childPath, directoryHint: .isDirectory)
                    let previous = priorFolders?[child.name]
                    children.append(DiskNode(
                        id: previous?.inode == child.inode ? previous?.id ?? UUID() : UUID(),
                        url: url, isDirectory: true, modifiedDate: child.needsPermission ? nil : child.modifiedDate,
                        changeDate: child.needsPermission ? nil : child.changeDate, inode: child.inode,
                        isAccessible: !child.needsPermission, name: child.name
                    ))
                } else {
                    let url = URL(filePath: childPath, directoryHint: .notDirectory)
                    children.append(DiskNode(
                        url: url, isDirectory: false, logicalSize: child.logicalSize,
                        allocatedSize: child.allocatedSize, modifiedDate: child.modifiedDate, changeDate: child.changeDate, name: child.name
                    ))
                    delta.files += 1
                    delta.bytes += child.logicalSize
                }
                delta.items += 1
                if delta.items == 256 || (isRoot && children.count == 1) {
                    await progress.add(delta, path: path)
                    delta = ScanProgressReporter.Counts()
                }
            }
            if delta.items > 0 || listing.entries.isEmpty {
                await progress.add(delta, path: path)
            }
            if let snapshots {
                await snapshots.record(folderID: folder.id, ancestors: ancestors, children: children,
                                       isAccessible: listing.isAccessible)
            }

            let childAncestors = snapshots == nil ? [] : ancestors + [folder.id]
            if !directories.isEmpty {
                try await withThrowingTaskGroup(of: (Int, DiskNode).self) { group in
                    for index in directories {
                        let child = children[index]
                        let childPath = DirectoryEntries.childPath(path, child.name)
                        let previous = priorFolders?[child.name].flatMap { $0.inode == child.inode ? $0 : nil }
                        let plan = routes.map { ScanChanges.events($0.children[child.name] ?? ChangedDirectories()) } ?? changes
                        if index != directories.last && claimSlot() {
                            group.addTask {
                                defer { slots.withLock { $0 += 1 } }
                                return (index, try await scanDirectory(
                                    child, path: childPath, ancestors: childAncestors, cached: previous, changes: plan
                                ))
                            }
                        } else {
                            children[index] = try await scanDirectory(
                                child, path: childPath, ancestors: childAncestors, cached: previous, changes: plan
                            )
                        }
                    }
                    for try await (index, child) in group { children[index] = child }
                }
            }
            try Task.checkCancellation()
            return rebuilt(folder, children: children, accessible: listing.isAccessible,
                           hasExcludedPlaceholders: hasExcludedPlaceholders)
        }

        private func refreshChildren(
            _ folder: DiskNode, path: String, routes: ChangedDirectories?
        ) async throws -> DiskNode {
            guard folder.folderCount > 0 else { return folder }
            // Small or file-heavy listings are cheaper to probe by their cached directory names.
            let bulk = routes == nil && folder.children.count <= 128
                && folder.children.lazy.filter(\.isDirectory).prefix(8).count == 8
                ? try? DirectoryEntries.readSubdirectories(path: path, decision: pathDecision) : nil
            var updated: [DiskNode]? = nil
            try await withThrowingTaskGroup(of: (Int, DiskNode).self) { group in
                for (index, child) in folder.children.enumerated() where child.isDirectory {
                    let plan: ScanChanges
                    if let routes {
                        let route = routes.children[child.name]
                        guard let route else { continue }
                        plan = .events(route)
                    } else {
                        plan = .metadata
                    }
                    let childPath = DirectoryEntries.childPath(path, child.name)
                    let entry = bulk?[child.name]
                    if claimSlot() {
                        group.addTask {
                            defer { slots.withLock { $0 += 1 } }
                            return (index, try await refreshChild(child, path: childPath, entry: entry, changes: plan))
                        }
                    } else {
                        let refreshed = try await refreshChild(child, path: childPath, entry: entry, changes: plan)
                        if refreshed.treeGeneration != child.treeGeneration {
                            if updated == nil { updated = folder.children }
                            updated?[index] = refreshed
                        }
                    }
                }
                for try await (index, child) in group where child.treeGeneration != folder.children[index].treeGeneration {
                    if updated == nil { updated = folder.children }
                    updated?[index] = child
                }
            }
            return updated.map {
                rebuilt(folder, children: $0, accessible: folder.isAccessible,
                        hasExcludedPlaceholders: folder.hasExcludedPlaceholders)
            } ?? folder
        }

        private func refreshChild(
            _ child: DiskNode, path: String, entry: DirectoryEntries.Entry?, changes: ScanChanges
        ) async throws -> DiskNode {
            try Task.checkCancellation()
            if pathDecision(path) == .needsPermission {
                return child.isAccessible || !child.children.isEmpty
                    ? rebuilt(child, children: [], accessible: false, hasExcludedPlaceholders: false)
                    : child
            }
            let info = entry == nil ? try? DirectoryEntries.metadata(at: path) : nil
            let mtime = entry?.modifiedDate ?? info.map { DirectoryEntries.date($0.st_mtimespec) }
            let ctime = entry?.changeDate ?? info.map { DirectoryEntries.date($0.st_ctimespec) }
            let inode = entry?.inode ?? info?.st_ino ?? 0
            if case .metadata = changes, child.isAccessible, child.modifiedDate == mtime {
                // Some filesystems report different inode numbers through bulk attributes and lstat.
                return try await refreshChildren(child, path: path, routes: nil)
            }
            let current = DiskNode(
                id: child.id, url: child.url, isDirectory: true, modifiedDate: mtime, changeDate: ctime, inode: inode,
                name: child.name, treeGeneration: child.treeGeneration
            )
            return try await scanDirectory(current, path: path, cached: current.inode == child.inode ? child : nil, changes: changes)
        }

        private func pathDecision(_ path: String) -> ScanPathPolicy.Decision {
            policy.decision(for: path, fullDiskAccess: access.withLock { status in
                if let status { return status }
                let detected = detectFullDiskAccess()
                status = detected
                return detected
            })
        }

        private func rebuilt(
            _ folder: DiskNode, children: [DiskNode], accessible: Bool, hasExcludedPlaceholders: Bool
        ) -> DiskNode {
            DiskNode(
                id: folder.id, url: folder.url, isDirectory: true, modifiedDate: folder.modifiedDate,
                changeDate: folder.changeDate, inode: folder.inode, isAccessible: accessible,
                hasExcludedPlaceholders: hasExcludedPlaceholders, children: children, name: folder.name,
                treeGeneration: folder.treeGeneration + 1
            )
        }

        private func claimSlot() -> Bool {
            slots.withLock { available in
                guard available > 0 else { return false }
                available -= 1
                return true
            }
        }
    }
}
