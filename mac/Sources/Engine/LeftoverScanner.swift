import Darwin
import Foundation

struct LeftoverScanner: Sendable {
    enum Progress: Sendable {
        case installedApps, libraryLocations
        case sizing(completed: Int, total: Int)
    }

    private static let userLocationKinds: [LeftoverCandidate.LocationKind] = [
        .applicationSupport, .caches, .preferences, .containers, .groupContainers, .savedState,
        .logs, .httpStorages, .webkit, .launchAgents,
    ]
    private static let systemLocationKinds: [LeftoverCandidate.LocationKind] = [
        .applicationSupport, .caches, .preferences, .launchAgents, .launchDaemons,
    ]

    var home = FileManager.default.homeDirectoryForCurrentUser
    var systemRoot = URL(filePath: "/", directoryHint: .isDirectory)
    var workspace: any ApplicationWorkspace = SystemApplicationWorkspace()
    var processNames: @Sendable () -> Set<String> = { ProcessNames.running() }
    var exclusions = ScanExclusions.current()

    func scan(
        onProgress: @escaping @Sendable (Progress) async -> Void = { _ in }
    ) async throws -> LeftoverScanResult {
        let worker = Task.detached(priority: .utility) {
            try await scanOffMainActor(onProgress: onProgress)
        }
        return try await withTaskCancellationHandler {
            let result = try await worker.value
            try Task.checkCancellation()
            return result
        } onCancel: {
            worker.cancel()
        }
    }

    private func scanOffMainActor(
        onProgress: @Sendable (Progress) async -> Void
    ) async throws -> LeftoverScanResult {
        await onProgress(.installedApps)
        let apps = InstalledAppsScanner(home: home, systemRoot: systemRoot, workspace: workspace)
        var inventory = try apps.scan()
        let tools = try CommandLineToolsScanner(home: home, systemRoot: systemRoot).names()
        await onProgress(.libraryLocations)
        var skipped: [SkippedLeftoverLocation] = []
        var candidates: [LeftoverCandidate] = []
        for (root, domain, kinds) in [
            (home, LeftoverCandidate.Domain.user, Self.userLocationKinds),
            (systemRoot, .system, Self.systemLocationKinds),
        ] {
            for kind in kinds {
                try Task.checkCancellation()
                let folder = root.appending(path: "Library").appending(path: kind.rawValue)
                do {
                    let children = try FileManager.default.contentsOfDirectory(
                        at: folder, includingPropertiesForKeys: [.isDirectoryKey], options: .skipsHiddenFiles
                    ).filter { !exclusions.excludesCloudLocation(path: $0.path, homePath: home.path) }
                    for child in children {
                        try Task.checkCancellation()
                        if [.preferences, .launchAgents, .launchDaemons].contains(kind),
                           child.pathExtension.lowercased() != "plist" { continue }
                        candidates.append(LeftoverCandidate(
                            url: child, name: child.lastPathComponent, kind: kind, domain: domain,
                            isDirectory: child.hasDirectoryPath
                        ))
                    }
                } catch {
                    try Task.checkCancellation()
                    if let issue = SkippedLeftoverLocation.readFailure(at: folder, error: error) { skipped.append(issue) }
                }
            }
        }
        try apps.addRegisteredApps(for: candidates, to: &inventory)
        skipped.append(contentsOf: inventory.skipped)
        let groups = LeftoverMatcher.match(
            installedApps: inventory.apps, candidates: candidates, executableNames: tools.union(processNames())
        )
        let flagged = groups.flatMap(\.members)
        await onProgress(.sizing(completed: 0, total: flagged.count))
        try Task.checkCancellation()

        let sizes = try await withThrowingTaskGroup(of: (SizedLeftover, [SkippedLeftoverLocation]).self) { tasks in
            var pending = flagged.makeIterator()
            for _ in 0..<min(4, flagged.count) {
                guard let candidate = pending.next() else { break }
                tasks.addTask { try Self.measure(candidate, exclusions: exclusions) }
            }
            var sizes: [URL: SizedLeftover] = [:]
            let clock = ContinuousClock()
            var lastUpdate = clock.now
            while let (item, issues) = try await tasks.next() {
                sizes[item.id] = item
                skipped.append(contentsOf: issues)
                try Task.checkCancellation()
                if let candidate = pending.next() {
                    tasks.addTask { try Self.measure(candidate, exclusions: exclusions) }
                }
                if clock.now - lastUpdate >= .milliseconds(160) || sizes.count == flagged.count {
                    await onProgress(.sizing(completed: sizes.count, total: flagged.count))
                    lastUpdate = clock.now
                }
            }
            return sizes
        }
        try Task.checkCancellation()
        let sizedGroups = groups.map { group in
            SizedLeftoverGroup(group: group, members: group.members.compactMap { sizes[$0.url] })
        }
        return LeftoverScanResult(
            groups: sizedGroups.sorted { $0.bytes == $1.bytes ? $0.id < $1.id : $0.bytes > $1.bytes },
            skippedLocations: Set(skipped).sorted { ($0.url.path, $0.reason) < ($1.url.path, $1.reason) }
        )
    }

    private static func measure(_ candidate: LeftoverCandidate, exclusions: ScanExclusions) throws -> (SizedLeftover, [SkippedLeftoverLocation]) {
        try Task.checkCancellation()
        var bytes: Int64 = 0
        var skipped: [SkippedLeftoverLocation] = []
        var measured = candidate
        do {
            let metadata = try DirectoryEntries.metadata(at: candidate.url.path)
            measured.isDirectory = metadata.st_mode & S_IFMT == S_IFDIR
            if measured.isDirectory {
                var folders = [candidate.url.path]
                while let folder = folders.popLast() {
                    try Task.checkCancellation()
                    do {
                        let listing = try DirectoryEntries.read(path: folder)
                        if !listing.isAccessible {
                            skipped.append(.init(url: URL(filePath: folder), reason: "Some entries could not be read.", permissionDenied: true))
                        }
                        for item in listing.entries {
                            try Task.checkCancellation()
                            let itemPath = DirectoryEntries.childPath(folder, item.name)
                            if exclusions.excludesDirectory(path: itemPath, name: item.name) ||
                                exclusions.excludesPlaceholder(path: itemPath, flags: item.flags, isRegular: item.isRegular) { continue }
                            if item.isDirectory {
                                folders.append(itemPath)
                            } else {
                                bytes += item.allocatedSize
                            }
                        }
                    } catch {
                        try Task.checkCancellation()
                        if let issue = SkippedLeftoverLocation.readFailure(at: URL(filePath: folder), error: error) {
                            skipped.append(issue)
                        }
                    }
                }
            } else {
                bytes = DirectoryEntries.Entry(name: candidate.name, metadata: metadata, url: candidate.url).allocatedSize
            }
        } catch {
            let issue = SkippedLeftoverLocation.readFailure(at: candidate.url, error: error)
            skipped.append(issue ?? .init(url: candidate.url, reason: "The item disappeared during the scan.", permissionDenied: false))
        }
        return (SizedLeftover(candidate: measured, bytes: bytes, sizeIsIncomplete: !skipped.isEmpty), skipped)
    }
}
