import Darwin
import Foundation

struct QuickCleanupScan: Sendable {
    struct Issue: Hashable, Sendable {
        let path: String
        let message: String
        let permissionDenied: Bool
    }

    var candidates: [QuickCleanupCandidate] = []
    var trashBytes: Int64?
    var trashSizeIsIncomplete = false
    var issues: Set<Issue> = []

    var reclaimableBytes: Int64 { candidates.reduce(0) { $0 + $1.bytes } }
}

struct QuickCleanupScanner: Sendable {
    static let minimumAgeDays = 90

    let home: URL
    var now = Date()
    var exclusions = ScanExclusions.current()
    var trashURL: URL { home.appending(path: ".Trash", directoryHint: .isDirectory) }

    func scan(classify: (URL, Bool) -> DeleteRisk) throws -> QuickCleanupScan {
        var result = QuickCleanupScan()
        for kind in QuickCleanupKind.allCases {
            let root = home.appending(path: kind.path, directoryHint: .isDirectory)
            for child in try children(of: root, issues: &result.issues)
                where !exclusions.excludesCloudLocation(path: child.path, homePath: home.path) {
                let entries = kind == .archives && isArchiveDay(child.lastPathComponent)
                    ? try children(of: child, issues: &result.issues) : [child]
                for entry in entries {
                    try Task.checkCancellation()
                    do {
                        if let candidate = try candidate(at: entry, kind: kind, classify: classify, issues: &result.issues) {
                            result.candidates.append(candidate)
                        }
                    } catch {
                        try record(error, at: entry, issues: &result.issues)
                    }
                }
            }
        }
        result.candidates.sort { ($0.kind.rawValue, -$0.bytes, $0.url.path) < ($1.kind.rawValue, -$1.bytes, $1.url.path) }

        var trashIssues: Set<QuickCleanupScan.Issue> = []
        do {
            let info = try directoryMetadata(at: trashURL.path)
            result.trashBytes = try measure(trashURL, info: info, issues: &trashIssues)
        } catch {
            if isMissing(error) { result.trashBytes = 0 }
            try record(error, at: trashURL, issues: &trashIssues)
        }
        result.trashSizeIsIncomplete = !trashIssues.isEmpty
        result.issues.formUnion(trashIssues)
        return result
    }

    func validateForTrash(
        _ item: QuickCleanupCandidate, confirmation: TrashConfirmation, classify: (URL, Bool) -> DeleteRisk
    ) throws {
        let root = home.appending(path: item.kind.path, directoryHint: .isDirectory)
        let parentPath = (item.url.path as NSString).deletingLastPathComponent
        let parent = parentPath as NSString
        guard parentPath == root.path ||
            (item.kind == .archives && parent.deletingLastPathComponent == root.path &&
             isArchiveDay(parent.lastPathComponent)) else {
            throw CocoaError(.fileWriteInvalidFileName)
        }
        let parentInfo = try directoryMetadata(at: parentPath)
        let info = try DirectoryEntries.metadata(at: item.url.path)
        guard info.st_dev == parentInfo.st_dev, CleanupItemVersion(info) == item.version,
              try details(at: item.url, kind: item.kind, info: info) != nil else {
            throw CocoaError(.fileWriteUnknown, userInfo: [
                NSLocalizedDescriptionKey: "This item changed after the preview. Refresh and review it again.",
            ])
        }
        let risk = item.kind.risk(at: item.url, isDirectory: info.st_mode & S_IFMT == S_IFDIR, classify: classify)
        guard confirmation.permits(risk.level) else {
            throw CocoaError(.fileWriteNoPermission, userInfo: [NSLocalizedDescriptionKey: risk.reason])
        }
    }

    private func candidate(
        at url: URL, kind: QuickCleanupKind, classify: (URL, Bool) -> DeleteRisk,
        issues: inout Set<QuickCleanupScan.Issue>
    ) throws -> QuickCleanupCandidate? {
        let info = try DirectoryEntries.metadata(at: url.path)
        guard let details = try details(at: url, kind: kind, info: info) else { return nil }
        let parent = try DirectoryEntries.metadata(at: (url.path as NSString).deletingLastPathComponent)
        guard info.st_dev == parent.st_dev else { return nil }
        var itemIssues = details.issues
        let bytes = try measure(url, info: info, issues: &itemIssues)
        issues.formUnion(itemIssues)
        let risk = kind.risk(at: url, isDirectory: info.st_mode & S_IFMT == S_IFDIR, classify: classify)
        return QuickCleanupCandidate(
            url: url, kind: kind, name: details.name, date: details.date, bytes: bytes,
            sizeIsIncomplete: !itemIssues.isEmpty,
            risk: !itemIssues.isEmpty && risk.level == .safe
                ? DeleteRisk(level: .caution, reason: "Some of this item’s contents could not be read.")
                : risk,
            version: CleanupItemVersion(info)
        )
    }

    private func details(
        at url: URL, kind: QuickCleanupKind, info: stat
    ) throws -> (name: String, date: Date?, issues: Set<QuickCleanupScan.Issue>)? {
        let type = info.st_mode & S_IFMT
        guard type == S_IFDIR || type == S_IFREG else { return nil }
        var name = url.lastPathComponent
        guard name != ".DS_Store" else { return nil }
        let modified = DirectoryEntries.date(info.st_mtimespec)
        var date: Date? = nil
        var issues: Set<QuickCleanupScan.Issue> = []
        switch kind {
        case .caches:
            guard !name.lowercased().hasPrefix("com.apple.") else { return nil }
        case .derivedData, .deviceSupport:
            guard type == S_IFDIR else { return nil }
        case .archives:
            guard type == S_IFDIR, url.pathExtension.lowercased() == "xcarchive" else { return nil }
            let parent = (url.path as NSString).deletingLastPathComponent as NSString
            date = archiveDate(parent.lastPathComponent) ?? modified
        case .backups:
            guard type == S_IFDIR else { return nil }
            let plistURL = url.appending(path: "Info.plist")
            do {
                if try DirectoryEntries.metadata(at: plistURL.path).st_mode & S_IFMT == S_IFREG {
                    let data = try Data(contentsOf: plistURL)
                    let plist = try PropertyListSerialization.propertyList(from: data, format: nil) as? [String: Any]
                    name = (plist?["Device Name"] as? String).flatMap { $0.isEmpty ? nil : $0 } ?? name
                    date = plist?["Last Backup Date"] as? Date
                }
            } catch {
                if DirectoryEntries.isPermissionError(error) { try record(error, at: plistURL, issues: &issues) }
            }
            date = date ?? modified
        case .downloads:
            date = modified
        }
        if let date, date >= now.addingTimeInterval(-Double(Self.minimumAgeDays) * 86_400) { return nil }
        return (name, date, issues)
    }

    private func children(of url: URL, issues: inout Set<QuickCleanupScan.Issue>) throws -> [URL] {
        do {
            let path = url.path
            _ = try directoryMetadata(at: path)
            return try FileManager.default.contentsOfDirectory(atPath: path).map {
                URL(filePath: DirectoryEntries.childPath(path, $0), directoryHint: .notDirectory)
            }
        } catch {
            try record(error, at: url, issues: &issues)
            return []
        }
    }

    private func directoryMetadata(at path: String) throws -> stat {
        // Check each component from the trusted home so intermediate links cannot redirect cleanup.
        let homePath = home.path
        guard path == homePath || path.hasPrefix(homePath + "/") else { throw POSIXError(.EINVAL) }
        var currentPath = homePath
        var info = try DirectoryEntries.metadata(at: currentPath)
        guard info.st_mode & S_IFMT == S_IFDIR else { throw POSIXError(.ENOTDIR) }
        for component in path.dropFirst(homePath.count).split(separator: "/") {
            guard component != ".", component != ".." else { throw POSIXError(.EINVAL) }
            currentPath += "/" + component
            info = try DirectoryEntries.metadata(at: currentPath)
            guard info.st_mode & S_IFMT == S_IFDIR else { throw POSIXError(.ENOTDIR) }
        }
        return info
    }

    private func measure(_ url: URL, info: stat, issues: inout Set<QuickCleanupScan.Issue>) throws -> Int64 {
        guard info.st_mode & S_IFMT == S_IFDIR else { return Int64(info.st_blocks) * 512 }
        var bytes: Int64 = 0
        var folders = [url.path]
        var linkedFiles: Set<RegularFileVersion.Identity> = []
        while let folder = folders.popLast() {
            try Task.checkCancellation()
            do {
                let listing = try DirectoryEntries.read(path: folder)
                if !listing.isAccessible {
                    try record(POSIXError(.EACCES), at: URL(filePath: folder), issues: &issues)
                }
                for child in listing.entries {
                    let path = DirectoryEntries.childPath(folder, child.name)
                    if exclusions.excludesDirectory(path: path, name: child.name) ||
                        exclusions.excludesPlaceholder(path: path, flags: child.flags, isRegular: child.isRegular) { continue }
                    if child.isDirectory {
                        if child.device == info.st_dev {
                            folders.append(path)
                        } else {
                            try record(POSIXError(.EXDEV), at: URL(filePath: path), issues: &issues)
                        }
                    } else if child.isRegular {
                        // Bulk entries sometimes lack file identity. Count their allocated bytes as reported.
                        let identity = RegularFileVersion.Identity(device: child.device, inode: child.inode)
                        if child.inode == 0 || linkedFiles.insert(identity).inserted { bytes += child.allocatedSize }
                    } else {
                        bytes += child.allocatedSize
                    }
                }
            } catch {
                try record(error, at: URL(filePath: folder), issues: &issues, ignoreMissing: false)
            }
        }
        return bytes
    }

    private func isArchiveDay(_ name: String) -> Bool {
        name.count == 10 && archiveDate(name) != nil
    }

    private func archiveDate(_ name: String) -> Date? {
        try? Date(name, strategy: .iso8601.year().month().day().dateSeparator(.dash))
    }

    private func isMissing(_ error: any Error) -> Bool {
        let nsError = error as NSError
        return (error as? POSIXError)?.code == .ENOENT ||
            (nsError.domain == NSCocoaErrorDomain &&
             [CocoaError.fileNoSuchFile.rawValue, CocoaError.fileReadNoSuchFile.rawValue].contains(nsError.code))
    }

    private func record(
        _ error: any Error, at url: URL, issues: inout Set<QuickCleanupScan.Issue>, ignoreMissing: Bool = true
    ) throws {
        if error is CancellationError { throw error }
        if ignoreMissing && isMissing(error) { return }
        issues.insert(.init(path: url.path, message: error.localizedDescription,
                            permissionDenied: DirectoryEntries.isPermissionError(error)))
    }
}
