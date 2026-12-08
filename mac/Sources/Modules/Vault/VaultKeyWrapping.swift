import CommonCrypto
import CryptoKit
import Foundation

struct VaultKeyFile: Codable, Sendable {
    var password: VaultKeyWrapper
    var recovery: VaultKeyWrapper
}

struct VaultKeyWrapper: Codable, Sendable {
    var salt: Data
    var nonce: Data
    var ciphertext: Data
    var tag: Data
    var iterations: Int
}

enum VaultKeyWrapping {
    static let iterations = 310_000
    static func makeKeyFile(masterSecret: Data, password: String, recoveryKey: String, randomBytes: (Int) throws -> Data = VaultRecoveryKey.secureBytes) throws -> VaultKeyFile {
        VaultKeyFile(password: try wrap(masterSecret, phrase: password, randomBytes: randomBytes), recovery: try wrap(masterSecret, phrase: VaultRecoveryKey.normalized(recoveryKey), randomBytes: randomBytes))
    }
    static func unwrapPassword(_ file: VaultKeyFile, password: String) throws -> Data { try unwrap(file.password, phrase: password) }
    static func unwrapRecovery(_ file: VaultKeyFile, recoveryKey: String) throws -> Data { try unwrap(file.recovery, phrase: VaultRecoveryKey.normalized(recoveryKey)) }
    static func changePassword(_ file: VaultKeyFile, oldPassword: String, newPassword: String, randomBytes: (Int) throws -> Data = VaultRecoveryKey.secureBytes) throws -> VaultKeyFile {
        let secret = try unwrapPassword(file, password: oldPassword)
        return try replacingPassword(
            in: file,
            masterSecret: secret,
            newPassword: newPassword,
            randomBytes: randomBytes
        )
    }
    static func rekey(_ file: VaultKeyFile, password: String, recoveryKey: String, randomBytes: (Int) throws -> Data = VaultRecoveryKey.secureBytes) throws -> VaultKeyFile {
        let secret = try unwrapPassword(file, password: password)
        return try replacingRecovery(
            in: file,
            masterSecret: secret,
            recoveryKey: recoveryKey,
            randomBytes: randomBytes
        )
    }
    static func replacingPassword(in file: VaultKeyFile, masterSecret: Data, newPassword: String, randomBytes: (Int) throws -> Data = VaultRecoveryKey.secureBytes) throws -> VaultKeyFile {
        VaultKeyFile(password: try wrap(masterSecret, phrase: newPassword, randomBytes: randomBytes), recovery: file.recovery)
    }
    static func replacingRecovery(in file: VaultKeyFile, masterSecret: Data, recoveryKey: String, randomBytes: (Int) throws -> Data = VaultRecoveryKey.secureBytes) throws -> VaultKeyFile {
        VaultKeyFile(password: file.password, recovery: try wrap(masterSecret, phrase: VaultRecoveryKey.normalized(recoveryKey), randomBytes: randomBytes))
    }
    private static func wrap(_ secret: Data, phrase: String, randomBytes: (Int) throws -> Data) throws -> VaultKeyWrapper {
        let salt = try randomBytes(16), nonceData = try randomBytes(12), key = try derive(phrase, salt: salt)
        let sealed = try AES.GCM.seal(secret, using: key, nonce: try AES.GCM.Nonce(data: nonceData))
        return VaultKeyWrapper(salt: salt, nonce: nonceData, ciphertext: sealed.ciphertext, tag: sealed.tag, iterations: iterations)
    }
    private static func unwrap(_ wrapper: VaultKeyWrapper, phrase: String) throws -> Data {
        do { return try AES.GCM.open(try AES.GCM.SealedBox(nonce: AES.GCM.Nonce(data: wrapper.nonce), ciphertext: wrapper.ciphertext, tag: wrapper.tag), using: try derive(phrase, salt: wrapper.salt, iterations: wrapper.iterations)) }
        catch { throw VaultError.wrongPassword }
    }
    private static func derive(_ phrase: String, salt: Data, iterations: Int = iterations) throws -> SymmetricKey {
        var output = Data(repeating: 0, count: 32)
        let outputLength = output.count
        let saltLength = salt.count
        let phraseLength = phrase.lengthOfBytes(using: .utf8)
        let status = output.withUnsafeMutableBytes { outputBytes in salt.withUnsafeBytes { saltBytes in
            CCKeyDerivationPBKDF(CCPBKDFAlgorithm(kCCPBKDF2), phrase, phraseLength, saltBytes.bindMemory(to: UInt8.self).baseAddress, saltLength, CCPseudoRandomAlgorithm(kCCPRFHmacAlgSHA256), UInt32(iterations), outputBytes.bindMemory(to: UInt8.self).baseAddress, outputLength)
        }}
        guard status == kCCSuccess else { throw VaultError.malformedKeyFile }
        return SymmetricKey(data: output)
    }
}
