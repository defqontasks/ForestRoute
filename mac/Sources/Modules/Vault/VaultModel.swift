import AppKit
import Foundation

@MainActor
final class VaultModel: ObservableObject {
    @Published private(set) var statuses: [VaultStatus] = []
    @Published var errorMessage: String?
    @Published var notice: String?
    @Published var isWorking = false
    @Published var lastActivity = Date()
    private let store: VaultStore
    private let runner: any VaultRunning
    private let keychain: any VaultKeychainManaging
    // Swift 6 deinitializers are nonisolated. These slots are private and are
    // otherwise read and written only on the main actor, but must be reachable
    // during teardown to release their non-Sendable AppKit objects.
    nonisolated(unsafe) private var timer: Timer?
    nonisolated(unsafe) private var sleepObserver: NSObjectProtocol?
    nonisolated(unsafe) private var screenLockObserver: NSObjectProtocol?

    init(store: VaultStore = VaultStore(), runner: any VaultRunning = VaultProcessRunner(), keychain: any VaultKeychainManaging = VaultKeychain()) {
        self.store = store
        self.runner = runner
        self.keychain = keychain
        refresh()
        observeLocks()
    }
    deinit {
        timer?.invalidate()
        if let sleepObserver { NSWorkspace.shared.notificationCenter.removeObserver(sleepObserver) }
        if let screenLockObserver { DistributedNotificationCenter.default().removeObserver(screenLockObserver) }
    }
    func refresh() {
        let records = store.load()
        let info = try? runner.run(VaultCommandBuilder.info)
        let mounts = info.map {
            VaultMountParser.mountedPaths(fromInfoPlist: $0.output)
        } ?? [:]

        statuses = records.map { record in
            VaultStatus(
                record: record,
                state: mounts[record.bundlePath] == nil ? .locked : .unlocked,
                mountPoint: mounts[record.bundlePath]
            )
        }
        scheduleAutoLock()
    }
    func create(name: String, folder: URL, sizeGB: Int, cipher: VaultCipher, password: String, recoveryKey: String, autoLockMinutes: Int) {
        let clean = VaultValidation.sanitizedName(name)
        if let validation = VaultValidation.validate(name: clean, sizeGB: sizeGB, folder: folder) { errorMessage = validation; return }
        isWorking = true; defer { isWorking = false }
        do { try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            let secret = try VaultRecoveryKey.secureBytes(VaultRecoveryKey.byteCount), bundle = folder.appendingPathComponent(clean).appendingPathExtension("sparsebundle")
            let result = try runner.run(VaultCommandBuilder.create(name: clean, folder: folder, sizeGB: sizeGB, cipher: cipher, masterSecret: secret)); guard result.status == 0 else { throw VaultError.commandFailed("macOS could not create the encrypted vault.") }
            try VaultKeyFileStore.write(VaultKeyWrapping.makeKeyFile(masterSecret: secret, password: password, recoveryKey: recoveryKey), bundle: bundle)
            var records = store.load(); records.append(VaultRecord(name: clean, bundlePath: bundle.path, displayFolder: folder.path, cipher: cipher, sizeGB: sizeGB, autoLockMinutes: autoLockMinutes)); try store.save(records); notice = "Vault created. Keep your recovery key somewhere safe."; refresh()
        } catch { errorMessage = error.localizedDescription }
    }
    func unlock(_ status: VaultStatus, password: String? = nil, recoveryKey: String? = nil) {
        isWorking = true; defer { isWorking = false }
        do { let bundle = URL(fileURLWithPath: status.record.bundlePath), file = try VaultKeyFileStore.read(bundle: bundle)
            let secret: Data
            if let password {
                secret = try VaultKeyWrapping.unwrapPassword(file, password: password)
            } else if let recoveryKey {
                secret = try VaultKeyWrapping.unwrapRecovery(file, recoveryKey: recoveryKey)
            } else if status.record.rememberInKeychain, let remembered = try keychain.password(for: status.id) {
                secret = try VaultKeyWrapping.unwrapPassword(file, password: remembered)
            } else {
                throw VaultError.wrongPassword
            }
            let result = try runner.run(VaultCommandBuilder.attach(bundle: bundle, masterSecret: secret)); guard result.status == 0 else { throw VaultError.wrongPassword }; lastActivity = Date(); refresh()
        } catch { errorMessage = error.localizedDescription }
    }
    func lock(_ status: VaultStatus, force: Bool = false) { guard let mount = status.mountPoint else { return }; isWorking = true; defer { isWorking = false }; do { let result = try runner.run(VaultCommandBuilder.detach(mountPoint: mount, force: force)); if result.status != 0 { notice = "Vault could not be locked because files may still be open. Close them and try again, or use Force Lock." }; refresh() } catch { errorMessage = error.localizedDescription } }
    func remove(_ status: VaultStatus) { do { try store.save(store.load().filter { $0.id != status.id }); refresh() } catch { errorMessage = error.localizedDescription } }
    func deleteFile(_ status: VaultStatus) { do { try FileManager.default.trashItem(at: URL(fileURLWithPath: status.record.bundlePath), resultingItemURL: nil); remove(status) } catch { errorMessage = error.localizedDescription } }
    func reveal(_ status: VaultStatus) { NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: status.record.bundlePath)]) }
    func setRememberInKeychain(_ enabled: Bool, for status: VaultStatus, password: String?) {
        errorMessage = nil
        do {
            if enabled {
                guard let password, !password.isEmpty else { throw VaultError.wrongPassword }
                let file = try VaultKeyFileStore.read(bundle: URL(fileURLWithPath: status.record.bundlePath))
                _ = try VaultKeyWrapping.unwrapPassword(file, password: password)
                try keychain.save(password: password, for: status.id)
            } else {
                try keychain.removePassword(for: status.id)
            }
            try updateRecord(status.record, rememberInKeychain: enabled)
            notice = enabled ? "Password will be available only while this Mac is unlocked." : "Remembered password removed from Keychain."
            refresh()
        } catch { errorMessage = error.localizedDescription }
    }
    func changePassword(_ status: VaultStatus, currentPassword: String?, recoveryKey: String?, newPassword: String) {
        errorMessage = nil
        guard newPassword.count >= 12 else { errorMessage = "Use a new password of at least 12 characters."; return }
        let didUpdate = rewrap(status, currentPassword: currentPassword, recoveryKey: recoveryKey) { file, secret in
            try VaultKeyWrapping.replacingPassword(in: file, masterSecret: secret, newPassword: newPassword)
        }
        if didUpdate, status.record.rememberInKeychain {
            do { try keychain.save(password: newPassword, for: status.id) } catch { errorMessage = error.localizedDescription }
        }
    }
    func rekeyRecovery(_ status: VaultStatus, currentPassword: String?, recoveryKey: String?, newRecoveryKey: String) {
        errorMessage = nil
        rewrap(status, currentPassword: currentPassword, recoveryKey: recoveryKey) { file, secret in
            try VaultKeyWrapping.replacingRecovery(in: file, masterSecret: secret, recoveryKey: newRecoveryKey)
        }
    }
    func verifyCredentials(for status: VaultStatus, currentPassword: String?, recoveryKey: String?) -> Bool {
        errorMessage = nil
        do {
            let file = try VaultKeyFileStore.read(bundle: URL(fileURLWithPath: status.record.bundlePath))
            if let currentPassword, !currentPassword.isEmpty {
                _ = try VaultKeyWrapping.unwrapPassword(file, password: currentPassword)
            } else if let recoveryKey, !recoveryKey.isEmpty {
                _ = try VaultKeyWrapping.unwrapRecovery(file, recoveryKey: recoveryKey)
            } else {
                throw VaultError.wrongPassword
            }
            return true
        } catch {
            errorMessage = error.localizedDescription
            return false
        }
    }
    func noteActivity() { lastActivity = Date() }
    private func updateRecord(_ record: VaultRecord, rememberInKeychain: Bool) throws {
        var records = store.load()
        guard let index = records.firstIndex(where: { $0.id == record.id }) else { return }
        records[index].rememberInKeychain = rememberInKeychain
        try store.save(records)
    }
    private func rewrap(_ status: VaultStatus, currentPassword: String?, recoveryKey: String?, transform: (VaultKeyFile, Data) throws -> VaultKeyFile) -> Bool {
        do {
            let bundle = URL(fileURLWithPath: status.record.bundlePath)
            let file = try VaultKeyFileStore.read(bundle: bundle)
            let secret: Data
            if let currentPassword, !currentPassword.isEmpty {
                secret = try VaultKeyWrapping.unwrapPassword(file, password: currentPassword)
            } else if let recoveryKey, !recoveryKey.isEmpty {
                secret = try VaultKeyWrapping.unwrapRecovery(file, recoveryKey: recoveryKey)
            } else {
                throw VaultError.wrongPassword
            }
            try VaultKeyFileStore.write(transform(file, secret), bundle: bundle)
            notice = "Vault credentials were updated."
            return true
        } catch {
            errorMessage = error.localizedDescription
            return false
        }
    }
    private func observeLocks() {
        sleepObserver = NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.willSleepNotification, object: nil, queue: .main) { [weak self] _ in
            Task { @MainActor in self?.lockAll() }
        }
        screenLockObserver = DistributedNotificationCenter.default().addObserver(forName: Notification.Name("com.apple.screenIsLocked"), object: nil, queue: .main) { [weak self] _ in
            Task { @MainActor in self?.lockAll() }
        }
    }
    private func lockAll() { statuses.filter { $0.state == .unlocked }.forEach { lock($0) } }
    private func scheduleAutoLock() { timer?.invalidate(); timer = Timer.scheduledTimer(withTimeInterval: 30, repeats: true) { [weak self] _ in Task { @MainActor in self?.autoLockIfNeeded() } } }
    private func autoLockIfNeeded() { let now = Date(); statuses.filter { $0.state == .unlocked && VaultAutoLock.shouldLock(lastActivity: lastActivity, now: now, minutes: $0.record.autoLockMinutes) }.forEach { lock($0) } }
}
