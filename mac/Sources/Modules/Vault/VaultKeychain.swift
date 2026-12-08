import Foundation
import Security

protocol VaultKeychainManaging {
    func password(for vaultID: UUID) throws -> String?
    func save(password: String, for vaultID: UUID) throws
    func removePassword(for vaultID: UUID) throws
}

enum VaultKeychainError: LocalizedError {
    case unexpectedStatus(OSStatus)

    var errorDescription: String? {
        "ForestRoute could not update this vault's Keychain item."
    }
}

struct VaultKeychain: VaultKeychainManaging {
    private static let service = "com.forestroute.vault.password"

    func password(for vaultID: UUID) throws -> String? {
        var query = baseQuery(for: vaultID)
        query[kSecReturnData as String] = true
        query[kSecMatchLimit as String] = kSecMatchLimitOne

        var result: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &result)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let data = result as? Data,
              let password = String(data: data, encoding: .utf8) else {
            throw VaultKeychainError.unexpectedStatus(status)
        }
        return password
    }

    func save(password: String, for vaultID: UUID) throws {
        let data = Data(password.utf8)
        let query = baseQuery(for: vaultID)
        let attributes: [String: Any] = [kSecValueData as String: data]
        let updateStatus = SecItemUpdate(query as CFDictionary, attributes as CFDictionary)
        if updateStatus == errSecSuccess { return }
        guard updateStatus == errSecItemNotFound else {
            throw VaultKeychainError.unexpectedStatus(updateStatus)
        }

        var item = query
        item[kSecValueData as String] = data
        item[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
        let addStatus = SecItemAdd(item as CFDictionary, nil)
        guard addStatus == errSecSuccess else {
            throw VaultKeychainError.unexpectedStatus(addStatus)
        }
    }

    func removePassword(for vaultID: UUID) throws {
        let status = SecItemDelete(baseQuery(for: vaultID) as CFDictionary)
        guard status == errSecSuccess || status == errSecItemNotFound else {
            throw VaultKeychainError.unexpectedStatus(status)
        }
    }

    private func baseQuery(for vaultID: UUID) -> [String: Any] {
        [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: Self.service,
            kSecAttrAccount as String: vaultID.uuidString
        ]
    }
}
