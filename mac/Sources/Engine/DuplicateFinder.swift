import CryptoKit
import Darwin
import Foundation

struct DuplicateFinder: Sendable {
    enum Progress: Equatable, Sendable {
        case collecting
        case samples(completed: Int, total: Int)
        case contents(completed: Int, total: Int)
    }

    typealias Report = @Sendable (Progress) async -> Void

    var minimumSize: Int64 = 1_000_000
    var includesPackageContents = false

    private static let sampleSize = 64 * 1024
    private static let chunkSize = 256 * 1024
    private static let workerLimit = 4

    private struct HashKey: Hashable {
        let size: Int64
        let digest: SHA256.Digest
    }

    func find(in root: DiskNode, report: Report = { _ in }) async throws -> [DuplicateGroup] {
        try Task.checkCancellation()
        await report(.collecting)
        let candidates = try collect(in: root)
        let partial = try await hash(candidates, full: false, report: report)
        let matches = partial.values.filter { $0.count > 1 }.flatMap { $0 }
        let exact = try await hash(matches, full: true, report: report)
        try Task.checkCancellation()
        return exact.values.compactMap { DuplicateGroup(files: $0) }.sorted(by: DuplicateGroup.wastesMore)
    }

    private func collect(in root: DiskNode) throws -> [DuplicateFile] {
        var sizes: [Int64: [DuplicateFile]] = [:]
        var identities: Set<RegularFileVersion.Identity> = []
        var ancestors: [UUID] = []

        func visit(_ node: DiskNode) throws {
            try Task.checkCancellation()
            guard node.isAccessible, node.logicalSize >= max(1, minimumSize) else { return }
            if node.isDirectory {
                if !includesPackageContents,
                   (try? node.url.resourceValues(forKeys: [.isPackageKey]).isPackage) == true { return }
                ancestors.append(node.id)
                defer { ancestors.removeLast() }
                for child in node.children { try visit(child) }
                return
            }

            let url = node.url
            guard let version = RegularFileVersion.read(at: url),
                  version.size == node.logicalSize, identities.insert(version.identity).inserted else { return }
            sizes[version.size, default: []].append(
                DuplicateFile(url: url, nodePath: ancestors + [node.id], version: version)
            )
        }

        try visit(root)
        return sizes.values.filter { $0.count > 1 }.flatMap { $0 }
    }

    private func hash(
        _ files: [DuplicateFile], full: Bool, report: Report
    ) async throws -> [HashKey: [DuplicateFile]] {
        func update(_ completed: Int) async {
            await report(full ? .contents(completed: completed, total: files.count)
                              : .samples(completed: completed, total: files.count))
        }

        try Task.checkCancellation()
        await update(0)
        return try await withThrowingTaskGroup(of: (DuplicateFile, SHA256.Digest?).self) { group in
            var remaining = files.makeIterator()
            for _ in 0..<min(Self.workerLimit, files.count) {
                guard let file = remaining.next() else { break }
                _ = group.addTaskUnlessCancelled { (file, try Self.digest(file, full: full)) }
            }

            var matches: [HashKey: [DuplicateFile]] = [:]
            var completed = 0
            let clock = ContinuousClock()
            var nextUpdate = clock.now
            for try await (file, digest) in group {
                try Task.checkCancellation()
                if let digest {
                    matches[HashKey(size: file.version.size, digest: digest), default: []].append(file)
                }
                if let next = remaining.next() {
                    _ = group.addTaskUnlessCancelled { (next, try Self.digest(next, full: full)) }
                }
                completed += 1
                if completed == files.count || clock.now >= nextUpdate {
                    await update(completed)
                    nextUpdate = clock.now + .milliseconds(100)
                }
            }
            try Task.checkCancellation()
            return matches
        }
    }

    private static func digest(_ file: DuplicateFile, full: Bool) throws -> SHA256.Digest? {
        try Task.checkCancellation()
        let fd = open(file.url.path, O_RDONLY | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC)
        guard fd >= 0 else { return nil }
        let handle = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
        defer { try? handle.close() }

        func matchesVersion() -> Bool {
            var info = stat()
            return fstat(fd, &info) == 0 && RegularFileVersion(info) == file.version
        }

        guard matchesVersion() else { return nil }
        do {
            var hash = SHA256()
            if full {
                try feed(handle, count: file.version.size, into: &hash)
            } else {
                let count = min(file.version.size, Int64(sampleSize))
                try feed(handle, count: count, into: &hash)
                if file.version.size > count {
                    try handle.seek(toOffset: UInt64(file.version.size - count))
                    try feed(handle, count: count, into: &hash)
                }
            }
            guard matchesVersion(), RegularFileVersion.read(at: file.url) == file.version else { return nil }
            return hash.finalize()
        } catch is CancellationError {
            throw CancellationError()
        } catch {
            return nil
        }
    }

    private static func feed(_ handle: FileHandle, count: Int64, into hash: inout SHA256) throws {
        var remaining = count
        while remaining > 0 {
            try Task.checkCancellation()
            guard let data = try handle.read(upToCount: Int(min(remaining, Int64(chunkSize)))), !data.isEmpty else {
                throw CocoaError(.fileReadCorruptFile)
            }
            hash.update(data: data)
            remaining -= Int64(data.count)
        }
    }
}
