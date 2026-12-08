import AppKit
import SwiftUI

struct VaultView: View {
    @ObservedObject var model: VaultModel
    @State private var showCreate = false
    @State private var unlockTarget: VaultStatus?
    @State private var deleteTarget: VaultStatus?
    @State private var passwordTarget: VaultStatus?
    @State private var rekeyTarget: VaultStatus?
    @State private var keychainTarget: VaultStatus?
    @AppStorage("forestRoute.vault.viewMode") private var savedMode = ToolkitViewMode.basic.rawValue

    private var mode: Binding<ToolkitViewMode> {
        Binding(get: { ToolkitViewMode(rawValue: savedMode) ?? .basic }, set: { savedMode = $0.rawValue })
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            ToolkitPageHeader(title: "Vault  BETA", subtitle: "Encrypted sparse bundles. Protects data at rest only while locked.", mode: mode)
            HStack {
                Button { showCreate = true } label: { Label("Create Vault", systemImage: "plus") }.buttonStyle(ForestActionStyle(prominent: true))
                Button { model.refresh() } label: { Label("Refresh", systemImage: "arrow.clockwise") }.buttonStyle(ForestActionStyle())
                Spacer()
            }
            Label("BETA: Keep backups. If both your password and recovery key are lost, your data is permanently unrecoverable. ForestRoute has no backdoor.", systemImage: "exclamationmark.triangle.fill")
                .font(ForestTheme.caption).forestWarning()
            if model.statuses.isEmpty {
                ContentUnavailableView("No Vaults Added", systemImage: "lock.shield", description: Text("Create a vault, or add a vault folder in a future beta update."))
            } else {
                List(model.statuses) { status in vaultRow(status) }.listStyle(.inset)
            }
            if mode.wrappedValue == .advanced { advancedNotes }
        }
        .forestModuleCard()
        .sheet(isPresented: $showCreate) { VaultCreateSheet(model: model) }
        .sheet(item: $unlockTarget) { VaultUnlockSheet(model: model, status: $0) }
        .sheet(item: $passwordTarget) { VaultChangePasswordSheet(model: model, status: $0) }
        .sheet(item: $rekeyTarget) { VaultRekeySheet(model: model, status: $0) }
        .sheet(item: $keychainTarget) { VaultKeychainSheet(model: model, status: $0) }
        .alert("Delete Vault File?", isPresented: Binding(get: { deleteTarget != nil }, set: { if !$0 { deleteTarget = nil } })) {
            Button("Move to Trash", role: .destructive) { if let target = deleteTarget { model.deleteFile(target) }; deleteTarget = nil }
            Button("Cancel", role: .cancel) { deleteTarget = nil }
        } message: { Text("This moves the sparse bundle to Trash. Open files, backups, snapshots, and mounted contents may remain elsewhere.") }
        .alert("Vault", isPresented: Binding(get: { model.errorMessage != nil }, set: { if !$0 { model.errorMessage = nil } })) {
            Button("OK") { model.errorMessage = nil }
        } message: { Text(model.errorMessage ?? "") }
    }

    private func vaultRow(_ status: VaultStatus) -> some View {
        HStack(spacing: 12) {
            Image(systemName: status.state == .unlocked ? "lock.open.fill" : "lock.fill")
                .foregroundStyle(status.state == .unlocked ? ForestTheme.lime : ForestTheme.muted)
            VStack(alignment: .leading) {
                Text(status.record.name).fontWeight(.semibold)
                Text("\(status.record.sizeGB) GB cap · \(status.record.cipher.title) · \(status.state.rawValue)")
                    .font(ForestTheme.caption).foregroundStyle(ForestTheme.muted)
                if mode.wrappedValue == .advanced {
                    Toggle("Remember password in Keychain", isOn: rememberBinding(for: status)).font(ForestTheme.caption)
                }
            }
            Spacer()
            if status.state == .locked {
                Button("Unlock") { unlockTarget = status }.buttonStyle(ForestActionStyle(prominent: true))
            } else {
                Button("Lock") { model.lock(status) }.buttonStyle(ForestActionStyle())
            }
            Button { model.reveal(status) } label: { Image(systemName: "folder") }.buttonStyle(ForestActionStyle())
            if mode.wrappedValue == .advanced {
                Menu {
                    Button("Change password…") { passwordTarget = status }
                    Button("Re-key recovery key…") { rekeyTarget = status }
                    Divider()
                    Button("Remove from list") { model.remove(status) }
                    Button("Delete file…", role: .destructive) { deleteTarget = status }
                    if status.state == .unlocked { Button("Force Lock…", role: .destructive) { model.lock(status, force: true) } }
                } label: { Image(systemName: "ellipsis") }.buttonStyle(ForestActionStyle())
            }
        }.padding(.vertical, 4)
    }

    private func rememberBinding(for status: VaultStatus) -> Binding<Bool> {
        Binding(get: { status.record.rememberInKeychain }, set: { enabled in
            if enabled { keychainTarget = status }
            else { model.setRememberInKeychain(false, for: status, password: nil) }
        })
    }

    private var advancedNotes: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text("Advanced safeguards").font(ForestTheme.heading)
            Text("Changing a password or recovery key only rewraps the vault key; it does not re-encrypt vault contents. Re-keying permanently disables the old recovery key.")
            Text("Keychain remembering is off by default. When enabled, the password is stored as a generic Keychain password item available only while this Mac is unlocked, and is removed when disabled. Vaults lock on sleep and screen lock; open files can prevent a clean eject.")
        }
        .font(ForestTheme.caption).foregroundStyle(ForestTheme.muted).padding(12).forestCard()
    }
}

private struct VaultCreateSheet: View {
    @Environment(\.dismiss) private var dismiss
    @ObservedObject var model: VaultModel
    @State private var name = ""
    @State private var password = ""
    @State private var confirm = ""
    @State private var recoveryKey = ""
    @State private var acknowledged = false
    @State private var folder = FileManager.default.urls(for: .documentDirectory, in: .userDomainMask)[0].appendingPathComponent("ForestRoute Vaults", isDirectory: true)
    @State private var sizeGB = 10
    @State private var cipher = VaultCipher.aes256
    @State private var autoLock = 15
    @State private var showingRecovery = false

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(showingRecovery ? "Save Your Recovery Key" : "Create Vault").font(ForestTheme.title)
            if showingRecovery {
                Text("This is the only time ForestRoute can show this recovery key. Save it now. Anyone with this key can unlock the vault.").forestWarning()
                Text(recoveryKey).font(.system(.body, design: .monospaced)).textSelection(.enabled).padding(10).forestCard()
                Button("Copy Recovery Key") { copy(recoveryKey) }.buttonStyle(ForestActionStyle())
                Toggle("I have saved it somewhere safe", isOn: $acknowledged)
                HStack {
                    Button("Back") { showingRecovery = false }.buttonStyle(ForestActionStyle()); Spacer()
                    Button("Create Vault") { model.create(name: name, folder: folder, sizeGB: sizeGB, cipher: cipher, password: password, recoveryKey: recoveryKey, autoLockMinutes: autoLock); password = ""; confirm = ""; dismiss() }
                        .buttonStyle(ForestActionStyle(prominent: true)).disabled(!acknowledged || model.isWorking)
                }
            } else {
                Form {
                    TextField("Vault name", text: $name)
                    HStack { Text("Location"); Spacer(); Text(folder.path).lineLimit(1); Button("Choose…") { chooseFolder() } }
                    Stepper("Size cap: \(sizeGB) GB", value: $sizeGB, in: 1...VaultValidation.maximumSizeGB)
                    SecureField("Password", text: $password)
                    SecureField("Confirm password", text: $confirm)
                    Text(password.count < 12 ? "Use a unique passphrase of at least 12 characters." : "Good length — use a unique passphrase.").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted)
                    Picker("Cipher", selection: $cipher) { ForEach(VaultCipher.allCases) { Text($0.title).tag($0) } }
                    Picker("Auto-lock", selection: $autoLock) { Text("Off").tag(0); ForEach([5, 15, 30, 60], id: \.self) { Text("\($0) minutes").tag($0) } }
                }
                HStack {
                    Button("Cancel") { dismiss() }.buttonStyle(ForestActionStyle()); Spacer()
                    Button("Continue") { recoveryKey = (try? VaultRecoveryKey.generate()) ?? ""; showingRecovery = !recoveryKey.isEmpty }
                        .buttonStyle(ForestActionStyle(prominent: true)).disabled(name.isEmpty || password.count < 12 || password != confirm)
                }
            }
        }.padding(22).frame(width: 520)
    }
    private func chooseFolder() { let panel = NSOpenPanel(); panel.canChooseDirectories = true; panel.canChooseFiles = false; panel.allowsMultipleSelection = false; if panel.runModal() == .OK, let url = panel.url { folder = url } }
}

private struct VaultUnlockSheet: View {
    @Environment(\.dismiss) private var dismiss
    @ObservedObject var model: VaultModel
    let status: VaultStatus
    @State private var password = ""
    @State private var recovery = ""
    @State private var useRecovery = false
    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            VaultAuthenticationFields(password: $password, recovery: $recovery, useRecovery: $useRecovery, title: "Unlock \(status.record.name)")
            Text("The secret is supplied directly to macOS and is never saved in ForestRoute preferences or logs.")
                .font(ForestTheme.caption)
                .foregroundStyle(ForestTheme.muted)
            HStack {
                Button("Cancel") { dismiss() }.buttonStyle(ForestActionStyle())
                if status.record.rememberInKeychain {
                    Button("Use Remembered Password") {
                        model.unlock(status)
                        dismiss()
                    }
                    .buttonStyle(ForestActionStyle())
                }
                Spacer()
                Button("Unlock") {
                    model.unlock(status, password: useRecovery ? nil : password, recoveryKey: useRecovery ? recovery : nil)
                    password = ""
                    recovery = ""
                    dismiss()
                }
                .buttonStyle(ForestActionStyle(prominent: true))
                .disabled((useRecovery ? recovery : password).isEmpty)
            }
        }
        .padding(22)
        .frame(width: 440)
    }
}

private struct VaultChangePasswordSheet: View {
    @Environment(\.dismiss) private var dismiss
    @ObservedObject var model: VaultModel
    let status: VaultStatus
    @State private var password = ""
    @State private var recovery = ""
    @State private var useRecovery = false
    @State private var newPassword = ""
    @State private var confirm = ""
    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            VaultAuthenticationFields(password: $password, recovery: $recovery, useRecovery: $useRecovery, title: "Change Password")
            SecureField("New password", text: $newPassword)
            SecureField("Confirm new password", text: $confirm)
            Text("This only rewraps the vault key. It does not re-encrypt vault contents.").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted)
            HStack { Button("Cancel") { dismiss() }.buttonStyle(ForestActionStyle()); Spacer(); Button("Change Password") { model.changePassword(status, currentPassword: useRecovery ? nil : password, recoveryKey: useRecovery ? recovery : nil, newPassword: newPassword); dismiss() }.buttonStyle(ForestActionStyle(prominent: true)).disabled((useRecovery ? recovery : password).isEmpty || newPassword.count < 12 || newPassword != confirm) }
        }.padding(22).frame(width: 440)
    }
}

private struct VaultRekeySheet: View {
    @Environment(\.dismiss) private var dismiss
    @ObservedObject var model: VaultModel
    let status: VaultStatus
    @State private var password = ""
    @State private var recovery = ""
    @State private var useRecovery = false
    @State private var newRecoveryKey = ""
    @State private var acknowledged = false
    @State private var showingNewKey = false
    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            if showingNewKey {
                Text("Save Your New Recovery Key").font(ForestTheme.title)
                Text("The old recovery key will stop working after you confirm this change. This new key is shown only now.").forestWarning()
                Text(newRecoveryKey).font(.system(.body, design: .monospaced)).textSelection(.enabled).padding(10).forestCard()
                Button("Copy Recovery Key") { copy(newRecoveryKey) }.buttonStyle(ForestActionStyle())
                Toggle("I have saved it somewhere safe", isOn: $acknowledged)
                HStack { Button("Back") { showingNewKey = false }.buttonStyle(ForestActionStyle()); Spacer(); Button("Replace Recovery Key") { model.rekeyRecovery(status, currentPassword: useRecovery ? nil : password, recoveryKey: useRecovery ? recovery : nil, newRecoveryKey: newRecoveryKey); dismiss() }.buttonStyle(ForestActionStyle(prominent: true)).disabled(!acknowledged) }
            } else {
                VaultAuthenticationFields(password: $password, recovery: $recovery, useRecovery: $useRecovery, title: "Re-key Recovery Key")
                Text("Verify with your password or current recovery key before generating a replacement.").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted)
                HStack { Button("Cancel") { dismiss() }.buttonStyle(ForestActionStyle()); Spacer(); Button("Generate New Key") { guard model.verifyCredentials(for: status, currentPassword: useRecovery ? nil : password, recoveryKey: useRecovery ? recovery : nil) else { return }; newRecoveryKey = (try? VaultRecoveryKey.generate()) ?? ""; showingNewKey = !newRecoveryKey.isEmpty }.buttonStyle(ForestActionStyle(prominent: true)).disabled((useRecovery ? recovery : password).isEmpty) }
            }
        }.padding(22).frame(width: 460)
    }
}

private struct VaultKeychainSheet: View {
    @Environment(\.dismiss) private var dismiss
    @ObservedObject var model: VaultModel
    let status: VaultStatus
    @State private var password = ""
    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Remember Password in Keychain").font(ForestTheme.title)
            Text("ForestRoute stores this vault password as a generic Keychain password item. It is available only while this Mac is unlocked, is off by default, and can be removed by turning this toggle off.").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted)
            SecureField("Vault password", text: $password)
            HStack { Button("Cancel") { dismiss() }.buttonStyle(ForestActionStyle()); Spacer(); Button("Remember Password") { model.setRememberInKeychain(true, for: status, password: password); password = ""; dismiss() }.buttonStyle(ForestActionStyle(prominent: true)).disabled(password.isEmpty) }
        }.padding(22).frame(width: 460)
    }
}

private struct VaultAuthenticationFields: View {
    @Binding var password: String
    @Binding var recovery: String
    @Binding var useRecovery: Bool
    let title: String
    var body: some View {
        Group {
            Text(title).font(ForestTheme.title)
            Picker("Verify with", selection: $useRecovery) { Text("Password").tag(false); Text("Recovery key").tag(true) }.pickerStyle(.segmented)
            if useRecovery { SecureField("Recovery key", text: $recovery) } else { SecureField("Password", text: $password) }
        }
    }
}

private func copy(_ value: String) { NSPasteboard.general.clearContents(); NSPasteboard.general.setString(value, forType: .string) }
