import CryptoKit
import Foundation

struct ScanCache: Sendable {
    private static let recordVersion: UInt32 = 1
    private static let pathPolicyVersion = 1
    static let formatVersion: UInt32 = 2
    static let snapshotLimit = 3
    static let standard = ScanCache(directory: FileManager.default.homeDirectoryForCurrentUser
        .appending(path: "Library/Caches/com.sas182.ForestRoute", directoryHint: .isDirectory))
    private static let writeLock = NSLock()

    let directory: URL

    struct Record: Sendable {
        let summary: ScanSummary
        let checkpoint: ScanCheckpoint
    }

    private struct Header: Codable {
        let root: String
        let exclusions: ScanExclusions
        let checkpoint: ScanCheckpoint
        let pathPolicyVersion: Int?
    }

    private struct Frame: Codable {
        let snapshot: ScanSnapshot
        let length: Int
    }

    private struct Packet {
        let snapshot: ScanSnapshot
        let data: Data
    }

    func file(for root: URL) -> URL {
        let digest = SHA256.hash(data: Data(root.path.utf8))
        let key = digest.map { String(format: "%02x", $0) }.joined()
        return directory.appending(path: key + ".scan", directoryHint: .notDirectory)
    }

    func load(root: URL, exclusions: ScanExclusions, snapshotID: UUID? = nil) throws -> Record? {
        let packets = try readPackets(root: root)
        let selected = if let snapshotID { packets.first { $0.snapshot.id == snapshotID } } else { packets.first }
        guard let selected, selected.snapshot.exclusions == exclusions else { return nil }
        do {
            return try Self.readRecord(selected.data, root: root) { reader, header in
                guard header.exclusions == exclusions else { return nil }
                // Old scans can contain the mounted Data tree. Keep them available as history.
                if snapshotID == nil, ScanPathPolicy.containsSystemVolumes(root: root.path),
                   header.pathPolicyVersion != Self.pathPolicyVersion { return nil }
                let tree = try reader.node(root: root, depth: 0)
                guard tree.isDirectory, reader.remaining == 0 else { return nil }
                var summary = ScanSummary(root: tree, skippedCount: tree.skippedFolderCount)
                summary.snapshot = selected.snapshot
                return Record(summary: summary, checkpoint: header.checkpoint)
            }
        } catch is CancellationError {
            throw CancellationError()
        } catch {
            return nil
        }
    }

    func history(root: URL, before current: ScanSnapshot) throws -> [ScanSnapshot] {
        let snapshots = try readPackets(root: root).map(\.snapshot)
        let earlier: [ScanSnapshot]
        if let index = snapshots.firstIndex(where: { $0.id == current.id }) {
            earlier = Array(snapshots.dropFirst(index + 1))
        } else {
            earlier = snapshots.filter { $0.date <= current.date }
        }
        return earlier.filter { $0.exclusions == current.exclusions }
    }

    func save(_ record: Record, root: URL, exclusions: ScanExclusions) throws {
        let snapshot = record.summary.snapshot ?? ScanSnapshot(exclusions: exclusions)
        let encoder = PropertyListEncoder()
        encoder.outputFormat = .binary
        let header = try encoder.encode(Header(root: root.path, exclusions: exclusions, checkpoint: record.checkpoint,
                                               pathPolicyVersion: Self.pathPolicyVersion))
        var writer = ScanCacheWriter()
        writer.data.reserveCapacity((record.summary.root.fileCount + record.summary.root.folderCount) * 40)
        writer.integer(Self.recordVersion)
        writer.integer(UInt32(header.count))
        writer.data.append(header)
        try writer.node(record.summary.root, isRoot: true)
        writer.data.append(contentsOf: SHA256.hash(data: writer.data))

        // Commit the newest record and its history in one atomic replacement.
        try Self.writeLock.withLock {
            var packets = [Packet(snapshot: snapshot, data: writer.data)]
            packets.append(contentsOf: try readPackets(root: root)
                .filter { $0.snapshot.id != snapshot.id }.prefix(Self.snapshotLimit - 1))
            let index = try encoder.encode(packets.map { Frame(snapshot: $0.snapshot, length: $0.data.count) })
            var archive = ScanCacheWriter()
            archive.data.reserveCapacity(8 + index.count + packets.reduce(0) { $0 + $1.data.count })
            archive.integer(Self.formatVersion)
            archive.integer(UInt32(index.count))
            archive.data.append(index)
            for packet in packets {
                try Task.checkCancellation()
                archive.data.append(packet.data)
            }
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true,
                                                    attributes: [.posixPermissions: 0o700])
            try Task.checkCancellation()
            try archive.data.write(to: file(for: root), options: .atomic)
        }
    }

    private func readPackets(root: URL) throws -> [Packet] {
        try Task.checkCancellation()
        do {
            let url = file(for: root)
            let data = try Data(contentsOf: url, options: .mappedIfSafe)
            return try data.withUnsafeBytes { bytes in
                var reader = ScanCacheReader(bytes: bytes)
                switch try reader.integer(UInt32.self) {
                case Self.recordVersion:
                    // Version 1 stored a single tree. Its modification date is the best available scan timestamp.
                    let date = try url.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate
                    let legacyID = UUID(uuid: (0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0))
                    return try Self.readRecord(data, root: root) { _, header in
                        [Packet(snapshot: ScanSnapshot(id: legacyID, date: date ?? .distantPast,
                                                             exclusions: header.exclusions),
                                data: data)]
                    } ?? []
                case Self.formatVersion:
                    let index = try reader.take(Int(reader.integer(UInt32.self)))
                    let frames = try PropertyListDecoder().decode([Frame].self, from: Data(index))
                    guard !frames.isEmpty, frames.count <= Self.snapshotLimit,
                          Set(frames.map { $0.snapshot.id }).count == frames.count else { return [] }
                    var packets: [Packet] = []
                    for frame in frames {
                        guard frame.length >= 40 else { return [] }
                        let start = data.endIndex - reader.remaining
                        _ = try reader.take(frame.length)
                        packets.append(Packet(snapshot: frame.snapshot, data: data[start..<(start + frame.length)]))
                    }
                    return reader.remaining == 0 ? packets : []
                default:
                    return []
                }
            }
        } catch is CancellationError {
            throw CancellationError()
        } catch {
            return []
        }
    }

    private static func readRecord<T>(
        _ data: Data, root: URL,
        _ read: (inout ScanCacheReader, Header) throws -> T?
    ) throws -> T? {
        guard data.count >= 40, SHA256.hash(data: data.dropLast(32)).elementsEqual(data.suffix(32)) else { return nil }
        return try data.withUnsafeBytes { bytes in
            var reader = ScanCacheReader(bytes: UnsafeRawBufferPointer(rebasing: bytes.dropLast(32)))
            guard try reader.integer(UInt32.self) == Self.recordVersion else { return nil }
            let headerBytes = try reader.take(Int(reader.integer(UInt32.self)))
            let header = try PropertyListDecoder().decode(Header.self, from: Data(headerBytes))
            guard header.root == root.path else { return nil }
            return try read(&reader, header)
        }
    }
}
