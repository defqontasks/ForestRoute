import Foundation
import Security

enum VaultCipher: String, Codable, CaseIterable, Identifiable, Sendable {
    case aes256 = "AES-256"
    case aes128 = "AES-128"
    var id: String { rawValue }
    var title: String { rawValue }
}

enum VaultLockState: String, Codable, Sendable {
    case locked = "Locked"
    case unlocked = "Unlocked"
}

struct VaultRecord: Codable, Identifiable, Equatable, Sendable {
    var id: UUID
    var name: String
    var bundlePath: String
    var displayFolder: String
    var cipher: VaultCipher
    var sizeGB: Int
    var autoLockMinutes: Int
    var rememberInKeychain: Bool

    init(id: UUID = UUID(), name: String, bundlePath: String, displayFolder: String, cipher: VaultCipher = .aes256, sizeGB: Int, autoLockMinutes: Int = 15, rememberInKeychain: Bool = false) {
        self.id = id; self.name = name; self.bundlePath = bundlePath; self.displayFolder = displayFolder
        self.cipher = cipher; self.sizeGB = sizeGB; self.autoLockMinutes = autoLockMinutes; self.rememberInKeychain = rememberInKeychain
    }

    private enum CodingKeys: String, CodingKey { case id, name, bundlePath, displayFolder, cipher, sizeGB, autoLockMinutes, rememberInKeychain }
    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        id = try values.decode(UUID.self, forKey: .id)
        name = try values.decode(String.self, forKey: .name)
        bundlePath = try values.decode(String.self, forKey: .bundlePath)
        displayFolder = try values.decode(String.self, forKey: .displayFolder)
        cipher = try values.decodeIfPresent(VaultCipher.self, forKey: .cipher) ?? .aes256
        sizeGB = try values.decode(Int.self, forKey: .sizeGB)
        autoLockMinutes = try values.decodeIfPresent(Int.self, forKey: .autoLockMinutes) ?? 15
        rememberInKeychain = try values.decodeIfPresent(Bool.self, forKey: .rememberInKeychain) ?? false
    }
}

struct VaultStatus: Identifiable, Equatable, Sendable {
    let record: VaultRecord
    let state: VaultLockState
    let mountPoint: String?
    var id: UUID { record.id }
}

enum VaultValidation {
    static let maximumSizeGB = 16_384
    static func sanitizedName(_ input: String) -> String {
        let allowed = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: " -_"))
        let cleaned = input.unicodeScalars.map { allowed.contains($0) ? Character($0) : "-" }
        return String(cleaned).trimmingCharacters(in: .whitespacesAndNewlines).replacingOccurrences(of: "  ", with: " ")
    }
    static func validate(name: String, sizeGB: Int, folder: URL, fileManager: FileManager = .default) -> String? {
        let clean = sanitizedName(name)
        guard !clean.isEmpty, clean.count <= 64 else { return "Use a vault name between 1 and 64 characters." }
        guard sizeGB >= 1 && sizeGB <= maximumSizeGB else { return "Vault size must be between 1 GB and \(maximumSizeGB) GB." }
        let target = folder.appendingPathComponent(clean).appendingPathExtension("sparsebundle")
        guard !fileManager.fileExists(atPath: target.path) else { return "A vault with that name already exists in this folder." }
        if let values = try? folder.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey]),
           let free = values.volumeAvailableCapacityForImportantUsage, free < Int64(sizeGB) * 1_073_741_824 {
            return "There is not enough free space for this vault's size cap."
        }
        return nil
    }
}

enum VaultRecoveryKey {
    static let byteCount = 32
    static func generate(randomBytes: (Int) throws -> Data = secureBytes) throws -> String {
        let data = try randomBytes(byteCount)
        return data.map { String(format: "%02X", $0) }.joined().chunked(every: 4).joined(separator: "-")
    }
    static func normalized(_ key: String) -> String {
        key.uppercased().filter(\.isHexDigit)
    }
    static func secureBytes(_ count: Int) throws -> Data {
        var data = Data(count: count)
        let status = data.withUnsafeMutableBytes { SecRandomCopyBytes(kSecRandomDefault, count, $0.baseAddress!) }
        guard status == errSecSuccess else { throw VaultError.randomnessUnavailable }
        return data
    }
}

extension String {
    fileprivate func chunked(every count: Int) -> [String] { stride(from: 0, to: self.count, by: count).map { String(self[index(startIndex, offsetBy: $0)..<index(startIndex, offsetBy: min($0 + count, self.count))]) } }
}

enum VaultError: LocalizedError {
    case randomnessUnavailable, wrongPassword, malformedKeyFile, commandFailed(String)
    var errorDescription: String? { switch self { case .randomnessUnavailable: "Secure random data was unavailable."; case .wrongPassword: "The password or recovery key is incorrect."; case .malformedKeyFile: "This vault's encrypted key data is missing or invalid."; case .commandFailed(let message): message } }
}
