import Darwin
import Foundation

struct PrivacyCleanupScanner: Sendable {
    let home: URL

    func scan() throws -> PrivacyCleanupScan {
        var result = PrivacyCleanupScan()
        for target in targets {
            try Task.checkCancellation()
            guard exists(target.url), !isSymbolicLink(target.url) else { continue }
            do {
                let measured = try measure(target.url)
                result.items.append(.init(url: target.url, kind: target.kind, bytes: measured.bytes,
                                          count: measured.count, incomplete: false, version: measured.version))
            } catch {
                if error is CancellationError { throw error }
                result.issues.insert(.init(path: target.url.path, message: error.localizedDescription,
                                           permissionDenied: DirectoryEntries.isPermissionError(error)))
            }
        }
        result.items.sort { ($0.kind.rawValue, $0.url.path) < ($1.kind.rawValue, $1.url.path) }
        return result
    }

    func validate(_ item: PrivacyCleanupItem) throws {
        guard targets.contains(where: { $0.kind == item.kind && $0.url.path == item.url.path }),
              exists(item.url), !isSymbolicLink(item.url) else {
            throw CocoaError(.fileWriteInvalidFileName)
        }
        guard CleanupItemVersion(try DirectoryEntries.metadata(at: item.url.path)) == item.version else {
            throw CocoaError(.fileWriteUnknown, userInfo: [
                NSLocalizedDescriptionKey: "This item changed after the preview. Refresh and review it again.",
            ])
        }
    }

    private var targets: [(kind: PrivacyCleanupKind, url: URL)] {
        let library = home.appending(path: "Library", directoryHint: .isDirectory)
        func path(_ value: String) -> URL { library.appending(path: value) }
        var result: [(PrivacyCleanupKind, URL)] = [
            (.safariCache, path("Caches/com.apple.Safari")),
            (.safariHistory, path("Safari/History.db")),
            (.safariHistory, path("Safari/History.db-wal")),
            (.safariHistory, path("Safari/History.db-shm")),
            (.chromeCache, path("Caches/Google/Chrome")),
            (.edgeCache, path("Caches/Microsoft Edge")),
        ]
        for browser in [(PrivacyCleanupKind.chromeHistory, "Google/Chrome"), (.edgeHistory, "Microsoft Edge")] {
            let root = path("Application Support/\(browser.1)")
            result += profileHistory(kind: browser.0, root: root)
        }
        let firefoxProfiles = path("Application Support/Firefox/Profiles")
        result.append((.firefoxCache, path("Caches/Firefox")))
        result += profileHistory(kind: .firefoxHistory, root: firefoxProfiles, filename: "places.sqlite")
        return result
    }

    private func profileHistory(kind: PrivacyCleanupKind, root: URL, filename: String = "History") -> [(PrivacyCleanupKind, URL)] {
        guard let names = try? FileManager.default.contentsOfDirectory(atPath: root.path) else { return [] }
        return names.filter { !$0.hasPrefix(".") }.flatMap { name in
            let base = root.appending(path: name, directoryHint: .isDirectory).appending(path: filename)
            return [(kind, base), (kind, URL(filePath: base.path + "-wal")), (kind, URL(filePath: base.path + "-shm"))]
        }
    }

    private func exists(_ url: URL) -> Bool {
        var info = stat()
        return lstat(url.path, &info) == 0
    }

    private func isSymbolicLink(_ url: URL) -> Bool {
        guard let info = try? DirectoryEntries.metadata(at: url.path) else { return true }
        return info.st_mode & S_IFMT == S_IFLNK
    }

    private func measure(_ url: URL) throws -> (bytes: Int64, count: Int, version: CleanupItemVersion) {
        let info = try DirectoryEntries.metadata(at: url.path)
        guard info.st_mode & S_IFMT == S_IFDIR else { return (Int64(info.st_blocks) * 512, 1, CleanupItemVersion(info)) }
        var bytes: Int64 = 0
        var count = 0
        let enumerator = FileManager.default.enumerator(at: url, includingPropertiesForKeys: [.isDirectoryKey, .fileAllocatedSizeKey], options: [.skipsPackageDescendants, .skipsHiddenFiles])
        while let entry = enumerator?.nextObject() as? URL {
            try Task.checkCancellation()
            let values = try entry.resourceValues(forKeys: [.isDirectoryKey, .fileAllocatedSizeKey])
            if values.isDirectory == true { continue }
            bytes += Int64(values.fileAllocatedSize ?? 0)
            count += 1
        }
        return (bytes, count, CleanupItemVersion(info))
    }
}
