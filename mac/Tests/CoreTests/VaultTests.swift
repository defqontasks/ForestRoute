import Foundation
import Testing
@testable import ForestRoute

@Test func vaultCommandsKeepSecretsOffTheArgumentVector() {
    let secret = Data(repeating: 7, count: 32)
    let create = VaultCommandBuilder.create(name: "Private", folder: URL(fileURLWithPath: "/tmp"), sizeGB: 4, cipher: .aes256, masterSecret: secret)
    #expect(create.arguments.contains("-stdinpass"))
    #expect(!create.arguments.joined(separator: " ").contains(secret.base64EncodedString()))
    #expect(create.arguments == ["create", "-encryption", "AES-256", "-stdinpass", "-type", "SPARSEBUNDLE", "-fs", "APFS", "-size", "4g", "-volname", "Private", "/tmp/Private.sparsebundle"])
    let attach = VaultCommandBuilder.attach(bundle: URL(fileURLWithPath: "/tmp/Private.sparsebundle"), masterSecret: secret)
    #expect(attach.arguments == ["attach", "-plist", "-stdinpass", "/tmp/Private.sparsebundle"])
    #expect(!attach.arguments.joined(separator: " ").contains(secret.base64EncodedString()))
    #expect(attach.standardInput == secret.base64EncodedData())
}

@Test func vaultMountParsersReadAttachAndPlistOutputs() throws {
    let attachPlist = Data("""
    <?xml version="1.0" encoding="UTF-8"?>
    <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
    <plist version="1.0"><dict><key>system-entities</key><array><dict><key>dev-entry</key><string>/dev/disk6s1</string><key>mount-point</key><string>/Volumes/Tst With Spaces</string></dict></array></dict></plist>
    """.utf8)
    #expect(VaultMountParser.mountPoint(fromAttachOutput: String(decoding: attachPlist, as: UTF8.self)) == "/Volumes/Tst With Spaces")
    #expect(VaultMountParser.mountPoint(fromAttachOutput: "/dev/disk6s1\t41504653-0000-11AA-AA11-00306543ECAC\t/Volumes/Tst\n") == "/Volumes/Tst")
    let data = try PropertyListSerialization.data(fromPropertyList: ["images": [["image-path": "/tmp/Private.sparsebundle", "system-entities": [["dev-entry": "/dev/disk6s1"]]]]], format: .xml, options: 0)
    #expect(VaultMountParser.detachTarget(fromInfoPlist: data, forBundlePath: "/tmp/Private.sparsebundle") == "/dev/disk6s1")
    let mountedData = try PropertyListSerialization.data(fromPropertyList: ["images": [["image-path": "/tmp/Private.sparsebundle", "system-entities": [["mount-point": "/Volumes/Private"]]]]], format: .xml, options: 0)
    #expect(VaultMountParser.mountedPaths(fromInfoPlist: mountedData)["/tmp/Private.sparsebundle"] == "/Volumes/Private")
}

@Test func vaultNameAndSizeValidationRejectUnsafeValues() {
    #expect(VaultValidation.sanitizedName("My/Vault!") == "My-Vault-")
    #expect(VaultValidation.validate(name: "", sizeGB: 1, folder: URL(fileURLWithPath: "/tmp")) != nil)
    #expect(VaultValidation.validate(name: "Safe", sizeGB: 0, folder: URL(fileURLWithPath: "/tmp")) != nil)
}

@Test func recoveryKeyHas256BitsAndGroupedFormat() throws {
    let key = try VaultRecoveryKey.generate(randomBytes: { Data(repeating: 0xAB, count: $0) })
    #expect(VaultRecoveryKey.normalized(key).count == VaultRecoveryKey.byteCount * 2)
    #expect(key.split(separator: "-").allSatisfy { $0.count == 4 })
}

@Test func keyWrappingWorksForPasswordRecoveryAndRewrap() throws {
    var counter: UInt8 = 0
    let random: (Int) throws -> Data = { count in defer { counter &+= 1 }; return Data(repeating: counter, count: count) }
    let secret = Data(repeating: 42, count: 32)
    let file = try VaultKeyWrapping.makeKeyFile(masterSecret: secret, password: "correct horse battery staple", recoveryKey: "AAAA-BBBB-CCCC-DDDD", randomBytes: random)
    #expect(try VaultKeyWrapping.unwrapPassword(file, password: "correct horse battery staple") == secret)
    #expect(try VaultKeyWrapping.unwrapRecovery(file, recoveryKey: "aaaa-bbbb-cccc-dddd") == secret)
    #expect(throws: VaultError.self) { try VaultKeyWrapping.unwrapPassword(file, password: "wrong password") }
    let changed = try VaultKeyWrapping.changePassword(file, oldPassword: "correct horse battery staple", newPassword: "another long password", randomBytes: random)
    #expect(try VaultKeyWrapping.unwrapPassword(changed, password: "another long password") == secret)
    #expect(try VaultKeyWrapping.unwrapRecovery(changed, recoveryKey: "AAAA-BBBB-CCCC-DDDD") == secret)
    let rekeyed = try VaultKeyWrapping.replacingRecovery(in: changed, masterSecret: secret, recoveryKey: "1111-2222-3333-4444", randomBytes: random)
    #expect(try VaultKeyWrapping.unwrapPassword(rekeyed, password: "another long password") == secret)
    #expect(try VaultKeyWrapping.unwrapRecovery(rekeyed, recoveryKey: "1111-2222-3333-4444") == secret)
    #expect(throws: VaultError.self) { try VaultKeyWrapping.unwrapRecovery(rekeyed, recoveryKey: "AAAA-BBBB-CCCC-DDDD") }
}

@Test func autoLockAndPersistenceExcludeSecrets() throws {
    let now = Date(), record = VaultRecord(name: "Private", bundlePath: "/tmp/Private.sparsebundle", displayFolder: "/tmp", sizeGB: 1)
    #expect(VaultAutoLock.shouldLock(lastActivity: now.addingTimeInterval(-900), now: now, minutes: 15))
    #expect(!VaultAutoLock.shouldLock(lastActivity: now.addingTimeInterval(-899), now: now, minutes: 15))
    let data = try JSONEncoder().encode(VaultList(vaults: [record])), json = String(decoding: data, as: UTF8.self)
    #expect(!json.localizedCaseInsensitiveContains("password"))
    #expect(!json.localizedCaseInsensitiveContains("recovery"))
    #expect(!json.localizedCaseInsensitiveContains("secret"))
}

@Test func vaultRecordDecodesExistingListsWithoutKeychainFlag() throws {
    let data = Data("""
    {"id":"00000000-0000-0000-0000-000000000001","name":"Private","bundlePath":"/tmp/Private.sparsebundle","displayFolder":"/tmp","cipher":"AES-256","sizeGB":1,"autoLockMinutes":15}
    """.utf8)
    let record = try JSONDecoder().decode(VaultRecord.self, from: data)
    #expect(!record.rememberInKeychain)
}

@MainActor @Test func rememberingPasswordUsesInjectedKeychainOnlyAfterVerification() throws {
    let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
    defer { try? FileManager.default.removeItem(at: folder) }
    let bundle = folder.appendingPathComponent("Private.sparsebundle", isDirectory: true)
    try FileManager.default.createDirectory(at: bundle, withIntermediateDirectories: true)
    let record = VaultRecord(name: "Private", bundlePath: bundle.path, displayFolder: folder.path, sizeGB: 1)
    try VaultKeyFileStore.write(VaultKeyWrapping.makeKeyFile(masterSecret: Data(repeating: 1, count: 32), password: "correct horse battery staple", recoveryKey: "AAAA-BBBB-CCCC-DDDD"), bundle: bundle)
    let store = VaultStore(url: folder.appendingPathComponent("vaults.json"))
    try store.save([record])
    let keychain = TestVaultKeychain()
    let model = VaultModel(store: store, runner: TestVaultRunner(), keychain: keychain)
    let status = VaultStatus(record: record, state: .locked, mountPoint: nil)
    model.setRememberInKeychain(true, for: status, password: "wrong password")
    #expect(keychain.passwords[record.id] == nil)
    model.setRememberInKeychain(true, for: status, password: "correct horse battery staple")
    #expect(keychain.passwords[record.id] == "correct horse battery staple")
    model.setRememberInKeychain(false, for: status, password: nil)
    #expect(keychain.passwords[record.id] == nil)
}

private final class TestVaultKeychain: VaultKeychainManaging {
    var passwords: [UUID: String] = [:]
    func password(for vaultID: UUID) throws -> String? { passwords[vaultID] }
    func save(password: String, for vaultID: UUID) throws { passwords[vaultID] = password }
    func removePassword(for vaultID: UUID) throws { passwords.removeValue(forKey: vaultID) }
}

private struct TestVaultRunner: VaultRunning {
    func run(_ command: VaultCommand) throws -> VaultCommandResult {
        VaultCommandResult(status: 0, output: Data(), error: Data())
    }
}

@MainActor @Test func vaultIsRegisteredAfterPrivacy() {
    let modules = ModuleRegistry.sections(batteryAvailable: false).flatMap(\.modules)
    let privacy = modules.firstIndex { $0.id == "privacy" }!, vault = modules.firstIndex { $0.id == "vault" }!
    #expect(vault == privacy + 1)
    #expect(ModuleRegistry.module(withID: "vault")?.badge == "BETA")
}
