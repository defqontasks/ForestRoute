import CoreServices
import Darwin
import Foundation

struct FSEventChanges: ScanChangeDetecting {
    let ignoredDirectory: String?
    var exclusions = ScanExclusions()

    func checkpoint(root: URL) -> ScanCheckpoint {
        guard let watch = Watch(root: root.path) else { return .init(eventID: 0, deviceUUID: nil) }
        let uuid = FSEventsCopyUUIDForDevice(watch.device)
        // Use the persisted volume history as the anchor, sampled before visiting the tree.
        let eventID = FSEventsGetLastEventIdForDeviceBeforeTime(watch.device, Date().timeIntervalSince1970)
        return .init(eventID: eventID, deviceUUID: uuid.map { CFUUIDCreateString(nil, $0) as String },
                     volumeRelative: true)
    }

    static func checkpointFallback(
        previous: ScanCheckpoint, current: ScanCheckpoint, root: String
    ) -> ScanChangeDecision? {
        if root == "/" { return .init(changes: .metadata, reason: "system_root") }
        guard let currentUUID = current.deviceUUID else {
            return .init(changes: .metadata, reason: "device_uuid_unavailable")
        }
        guard isHistoryID(current.eventID) else { return .init(changes: .metadata, reason: "event_id_unavailable") }
        guard let previousUUID = previous.deviceUUID, isHistoryID(previous.eventID) else {
            return .init(changes: .metadata, reason: "missing_cached_checkpoint")
        }
        guard previous.volumeRelative == true else {
            return .init(changes: .metadata, reason: "legacy_checkpoint")
        }
        guard previousUUID == currentUUID else { return .init(changes: .metadata, reason: "device_uuid_changed") }
        guard previous.eventID <= current.eventID else {
            return .init(changes: .metadata, reason: "event_id_regressed")
        }
        return nil
    }

    private static func isHistoryID(_ id: UInt64) -> Bool {
        id != 0 && id != kFSEventStreamEventIdSinceNow
    }

    func changes(root: URL, since previous: ScanCheckpoint, until current: ScanCheckpoint) throws -> ScanChangeDecision {
        let path = root.path
        guard let watch = Watch(root: path) else { return .init(changes: .metadata, reason: "volume_path_unavailable") }
        if let fallback = Self.checkpointFallback(previous: previous, current: current, root: path) { return fallback }
        let ignoredPath = ignoredDirectory.flatMap { watch.pathRelativeToScan($0) }
        guard let mounts = watch.nestedMounts() else {
            return .init(changes: .metadata, reason: "mount_table_unavailable")
        }
        let nestedPaths = mounts.filter { relative in
            var parent = path
            for component in relative {
                parent = DirectoryEntries.childPath(parent, component)
                if parent == ignoredDirectory || exclusions.excludesDirectory(path: parent, name: component) {
                    return false
                }
            }
            return true
        }

        let history = History()
        let queue = DispatchQueue(label: "ForestRoute.FSEvents")
        var context = FSEventStreamContext()
        context.info = Unmanaged.passUnretained(history).toOpaque()
        let options = UInt32(kFSEventStreamCreateFlagWatchRoot | kFSEventStreamCreateFlagFileEvents
                             | kFSEventStreamCreateFlagNoDefer)
        guard let stream = FSEventStreamCreateRelativeToDevice(nil, { _, info, count, paths, flags, ids in
            guard let info else { return }
            let history = Unmanaged<History>.fromOpaque(info).takeUnretainedValue()
            let paths = paths.assumingMemoryBound(to: UnsafePointer<CChar>.self)
            for index in 0..<count {
                history.record(path: String(cString: paths[index]), flags: flags[index], id: ids[index])
            }
        }, &context, watch.device, [watch.relativePath] as CFArray, previous.eventID, 0.05, options) else {
            return .init(changes: .metadata, reason: "stream_create_failed")
        }
        defer { FSEventStreamRelease(stream) }
        FSEventStreamSetDispatchQueue(stream, queue)
        defer {
            FSEventStreamInvalidate(stream)
            withExtendedLifetime(history) { queue.sync {} }
        }
        guard FSEventStreamStart(stream) else { return .init(changes: .metadata, reason: "stream_start_failed") }
        defer { FSEventStreamStop(stream) }

        let deadline = ContinuousClock.now + .seconds(10)
        while history.finished.wait(timeout: .now() + .milliseconds(50)) == .timedOut {
            try Task.checkCancellation()
            if ContinuousClock.now >= deadline { break }
        }
        try Task.checkCancellation()
        // Include pending live events after replay has completed. The persisted cursor still
        // precedes the scan so events arriving later can be replayed on the next refresh.
        if queue.sync(execute: { history.canFlush }) { FSEventStreamFlushSync(stream) }
        try Task.checkCancellation()
        return queue.sync {
            history.decision(relativeRoot: watch.relativePath, ignoredPath: ignoredPath, nestedPaths: nestedPaths)
        }
    }

    private struct Watch {
        let device: dev_t
        let relativePath: String
        let root: String
        let mount: String

        init?(root: String) {
            var info = statfs()
            guard statfs(root, &info) == 0 else { return nil }
            let mount = withUnsafeBytes(of: info.f_mntonname) {
                String(cString: $0.baseAddress!.assumingMemoryBound(to: CChar.self))
            }
            let relativePath: String
            if mount == "/" {
                relativePath = String(root.dropFirst())
            } else if root == mount || root.hasPrefix(mount + "/") {
                relativePath = String(root.dropFirst(mount.count)).trimmingCharacters(in: CharacterSet(charactersIn: "/"))
            } else {
                // The Data volume is also presented through firmlinks such as /Users.
                guard let source = try? DirectoryEntries.metadata(at: root),
                      let target = try? DirectoryEntries.metadata(at: mount + root),
                      source.st_dev == target.st_dev, source.st_ino == target.st_ino else { return nil }
                relativePath = String(root.dropFirst())
            }
            self.root = root
            self.mount = mount
            self.relativePath = relativePath
            device = info.f_fsid.val.0
        }

        func pathRelativeToScan(_ path: String) -> String? {
            let physicalRoot = relativePath.isEmpty ? mount : DirectoryEntries.childPath(mount, relativePath)
            for prefix in [root, physicalRoot] {
                if path == prefix { return "" }
                let base = prefix == "/" ? prefix : prefix + "/"
                if path.hasPrefix(base) { return String(path.dropFirst(base.count)) }
            }
            return nil
        }

        func nestedMounts() -> [[String]]? {
            var mounts: UnsafeMutablePointer<statfs>?
            let count = getmntinfo_r_np(&mounts, MNT_NOWAIT)
            guard count > 0, let mounts else { return nil }
            defer { free(mounts) }
            return (0..<Int(count)).compactMap { index in
                let path = withUnsafeBytes(of: mounts[index].f_mntonname) {
                    String(cString: $0.baseAddress!.assumingMemoryBound(to: CChar.self))
                }
                guard let relative = pathRelativeToScan(path), !relative.isEmpty else { return nil }
                return relative.split(separator: "/").map(String.init)
            }
        }
    }

    // The stream queue owns this state. Tests can feed it historical events directly.
    final class History: @unchecked Sendable {
        let finished = DispatchSemaphore(value: 0)
        private var events: [String: UInt32] = [:]
        private var historyDone = false
        private var lossReason: String?
        var canFlush: Bool { historyDone && lossReason == nil }

        func record(path: String, flags: UInt32, id: UInt64) {
            let hadFinished = historyDone || lossReason != nil
            let dropped = UInt32(kFSEventStreamEventFlagUserDropped | kFSEventStreamEventFlagKernelDropped)
            let isHistoryDone = flags & UInt32(kFSEventStreamEventFlagHistoryDone) != 0
            if flags & UInt32(kFSEventStreamEventFlagRootChanged) != 0 {
                lossReason = "watch_root_changed"
            } else if flags & UInt32(kFSEventStreamEventFlagEventIdsWrapped) != 0 || flags & dropped != 0 {
                lossReason = "history_lost"
            } else if !isHistoryDone, !FSEventChanges.isHistoryID(id) {
                lossReason = "event_id_unavailable"
            }
            if isHistoryDone { historyDone = true }
            if !hadFinished, historyDone || lossReason != nil { finished.signal() }
            if !isHistoryDone, lossReason == nil {
                events[path, default: 0] |= flags
            }
        }

        func decision(relativeRoot: String, ignoredPath: String?, nestedPaths: [[String]] = []) -> ScanChangeDecision {
            if let lossReason { return .init(changes: .metadata, reason: lossReason) }
            guard historyDone else { return .init(changes: .metadata, reason: "history_timeout") }
            var directories = ChangedDirectories()
            for (rawPath, flags) in events {
                let path = rawPath.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
                let mustScan = flags & UInt32(kFSEventStreamEventFlagMustScanSubDirs) != 0
                let relative: Substring
                if relativeRoot.isEmpty {
                    relative = path[...]
                } else if path == relativeRoot {
                    relative = ""
                } else if path.hasPrefix(relativeRoot + "/") {
                    relative = path.dropFirst(relativeRoot.count + 1)
                } else {
                    if mustScan, path.isEmpty || relativeRoot.hasPrefix(path + "/") {
                        return .init(changes: .metadata, reason: "history_lost")
                    }
                    continue
                }
                if mustScan, relative.isEmpty { return .init(changes: .metadata, reason: "history_lost") }
                if let ignoredPath, relative == ignoredPath || relative.hasPrefix(ignoredPath + "/") { continue }
                let components = relative.split(separator: "/").map(String.init)
                let mountChanged = flags & UInt32(kFSEventStreamEventFlagMount | kFSEventStreamEventFlagUnmount) != 0
                let hardlink = flags & UInt32(kFSEventStreamEventFlagItemIsHardlink | kFSEventStreamEventFlagItemIsLastHardlink) != 0
                if mustScan || (mountChanged && !components.isEmpty) {
                    directories.insert(components[...], rescanSubtree: true)
                } else if !hardlink, flags == 0 || flags & UInt32(kFSEventStreamEventFlagItemIsDir) != 0 {
                    directories.insert(components[...])
                }
                if flags != 0 { directories.insert(components.dropLast()) }
            }
            let reason = directories.children.isEmpty && !directories.relist ? "no_changes" : "history_replayed"
            for mount in nestedPaths { directories.insert(mount[...], probeMetadata: true) }
            return .init(changes: .events(directories),
                         reason: nestedPaths.isEmpty ? reason : reason + "_with_nested_mounts")
        }
    }
}
