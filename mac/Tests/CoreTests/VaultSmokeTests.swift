import Foundation
import Testing
@testable import ForestRoute

@Test func VaultSmoke_realHDIUtilRoundTrip() throws {
    guard ProcessInfo.processInfo.environment["FR_VAULT_SMOKE"] == "1" else { return }

    let fileManager = FileManager.default
    let name = "FRSmoke" + UUID().uuidString.replacingOccurrences(of: "-", with: "")
    let folder = fileManager.temporaryDirectory.appendingPathComponent(name, isDirectory: true)
    let bundle = folder.appendingPathComponent(name).appendingPathExtension("sparsebundle")
    let password = "ForestRoute smoke password"
    let changedPassword = "ForestRoute changed smoke password"
    let knownContent = "ForestRoute vault smoke content " + UUID().uuidString
    let runner = VaultProcessRunner()
    var mountPoint: String?

    defer {
        vaultSmokeCleanup(bundle: bundle, mountPoint: mountPoint, runner: runner)
        try? fileManager.removeItem(at: folder)
    }

    try fileManager.createDirectory(at: folder, withIntermediateDirectories: true)
    let masterSecret = try VaultRecoveryKey.secureBytes(VaultRecoveryKey.byteCount)
    let recoveryKey = try VaultRecoveryKey.generate()
    try vaultSmokeRequireSuccess(
        runner.run(VaultCommandBuilder.create(name: name, folder: folder, sizeGB: 1, cipher: .aes256, masterSecret: masterSecret)),
        step: "create"
    )
    try VaultKeyFileStore.write(
        VaultKeyWrapping.makeKeyFile(masterSecret: masterSecret, password: password, recoveryKey: recoveryKey),
        bundle: bundle
    )

    mountPoint = try vaultSmokeMount(bundle: bundle, secret: VaultKeyWrapping.unwrapPassword(try VaultKeyFileStore.read(bundle: bundle), password: password), runner: runner)
    let fileURL = URL(fileURLWithPath: try #require(mountPoint)).appendingPathComponent("known-content.txt")
    try Data(knownContent.utf8).write(to: fileURL)
    #expect(try String(contentsOf: fileURL, encoding: .utf8) == knownContent)

    try vaultSmokeDetach(&mountPoint, runner: runner)
    #expect(!fileManager.fileExists(atPath: fileURL.deletingLastPathComponent().path))
    let bandsContainPlaintext = try vaultSmokeBandFilesContain(knownContent, bundle: bundle, fileManager: fileManager)
    #expect(!bandsContainPlaintext)

    mountPoint = try vaultSmokeMount(bundle: bundle, secret: VaultKeyWrapping.unwrapRecovery(try VaultKeyFileStore.read(bundle: bundle), recoveryKey: recoveryKey), runner: runner)
    let recoveryMountFile = URL(fileURLWithPath: try #require(mountPoint)).appendingPathComponent("known-content.txt")
    #expect(try String(contentsOf: recoveryMountFile, encoding: .utf8) == knownContent)
    try vaultSmokeDetach(&mountPoint, runner: runner)

    let oldKeyFile = try VaultKeyFileStore.read(bundle: bundle)
    let unwrappedSecret = try VaultKeyWrapping.unwrapPassword(oldKeyFile, password: password)
    try VaultKeyFileStore.write(
        VaultKeyWrapping.replacingPassword(in: oldKeyFile, masterSecret: unwrappedSecret, newPassword: changedPassword),
        bundle: bundle
    )
    mountPoint = try vaultSmokeMount(bundle: bundle, secret: VaultKeyWrapping.unwrapPassword(try VaultKeyFileStore.read(bundle: bundle), password: changedPassword), runner: runner)
    let changedPasswordMountFile = URL(fileURLWithPath: try #require(mountPoint)).appendingPathComponent("known-content.txt")
    #expect(try String(contentsOf: changedPasswordMountFile, encoding: .utf8) == knownContent)
    try vaultSmokeDetach(&mountPoint, runner: runner)
}

private func vaultSmokeMount(bundle: URL, secret: Data, runner: VaultProcessRunner) throws -> String {
    let result = try runner.run(VaultCommandBuilder.attach(bundle: bundle, masterSecret: secret))
    try vaultSmokeRequireSuccess(result, step: "attach")
    guard let mountPoint = VaultMountParser.mountPoint(fromAttachOutput: String(decoding: result.output, as: UTF8.self)) else {
        throw VaultSmokeError.missingMountPoint
    }
    return mountPoint
}

private func vaultSmokeDetach(_ mountPoint: inout String?, runner: VaultProcessRunner) throws {
    guard let mountedPath = mountPoint else { return }
    try vaultSmokeRequireSuccess(runner.run(VaultCommandBuilder.detach(mountPoint: mountedPath)), step: "detach")
    mountPoint = nil
}

private func vaultSmokeCleanup(bundle: URL, mountPoint: String?, runner: VaultProcessRunner) {
    let target = mountPoint ?? (try? runner.run(VaultCommandBuilder.info)).flatMap {
        VaultMountParser.detachTarget(fromInfoPlist: $0.output, forBundlePath: bundle.path)
    }
    guard let target else { return }
    _ = try? runner.run(VaultCommandBuilder.detach(mountPoint: target, force: true))
}

private func vaultSmokeBandFilesContain(_ content: String, bundle: URL, fileManager: FileManager) throws -> Bool {
    let bands = bundle.appendingPathComponent("bands", isDirectory: true)
    let files = try fileManager.contentsOfDirectory(at: bands, includingPropertiesForKeys: nil)
    let needle = Data(content.utf8)
    return try files.contains { try Data(contentsOf: $0).range(of: needle) != nil }
}

private func vaultSmokeRequireSuccess(_ result: VaultCommandResult, step: String) throws {
    guard result.status == 0 else { throw VaultSmokeError.commandFailed(step) }
}

private enum VaultSmokeError: Error {
    case commandFailed(String)
    case missingMountPoint
}
