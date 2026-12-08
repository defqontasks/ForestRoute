import Foundation

struct VaultList: Codable, Sendable { var vaults: [VaultRecord] = [] }

final class VaultStore {
    private let url: URL
    init(url: URL? = nil) {
        self.url = url ?? FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("ForestRoute", isDirectory: true).appendingPathComponent("vaults.json")
    }
    func load() -> [VaultRecord] { guard let data = try? Data(contentsOf: url), let list = try? JSONDecoder().decode(VaultList.self, from: data) else { return [] }; return list.vaults }
    func save(_ records: [VaultRecord]) throws { try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true); try JSONEncoder().encode(VaultList(vaults: records)).write(to: url, options: .atomic) }
}

enum VaultKeyFileStore {
    static func url(for bundle: URL) -> URL { bundle.appendingPathComponent("vault-keys.json") }
    static func write(_ file: VaultKeyFile, bundle: URL) throws { try JSONEncoder().encode(file).write(to: url(for: bundle), options: .atomic) }
    static func read(bundle: URL) throws -> VaultKeyFile { guard let value = try? JSONDecoder().decode(VaultKeyFile.self, from: Data(contentsOf: url(for: bundle))) else { throw VaultError.malformedKeyFile }; return value }
}

struct VaultAutoLock {
    static func shouldLock(lastActivity: Date, now: Date, minutes: Int) -> Bool { minutes > 0 && now.timeIntervalSince(lastActivity) >= Double(minutes * 60) }
}
