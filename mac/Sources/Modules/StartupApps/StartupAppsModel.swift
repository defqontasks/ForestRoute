import Foundation
import Observation
import Security
import ServiceManagement

@MainActor
final class StartupAppsModel: ObservableObject {
    @Published private(set) var startupItems: [StartupItem] = []
    @Published private(set) var applications: [StartupApplication] = []
    @Published var message: String?
    @Published var isLoading = false

    func refresh() {
        isLoading = true
        Task.detached { [weak self] in
            let result = StartupAppsScanner().scan()
            await MainActor.run {
                self?.startupItems = result.startupItems
                self?.applications = result.apps
                self?.isLoading = false
            }
        }
    }

    func setEnabled(_ enabled: Bool, for item: StartupItem) {
        if item.location == .loginItem {
            do {
                if enabled { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
                refresh()
            } catch { message = "Could not update ForestRoute’s login item: \(error.localizedDescription)" }
            return
        }
        if item.location.requiresAdministrator {
            requestAdministrator(for: item)
            return
        }
        let uid = getuid()
        let domain = "user/\(uid)"
        let command = enabled ? "bootstrap" : "bootout"
        let result = ProcessRunner.run("/bin/launchctl", arguments: [command, domain, item.url.path])
        if result.status == 0 { refresh() }
        else { message = "Could not \(enabled ? "load" : "unload") \(item.label): \(result.output.trimmingCharacters(in: .whitespacesAndNewlines))" }
    }

    func requestAdministrator(for item: StartupItem) {
        var authorization: AuthorizationRef?
        let status = AuthorizationCreate(nil, nil, [], &authorization)
        guard status == errAuthorizationSuccess, let authorization else {
            message = "Administrator authorization was denied; \(item.label) was not changed."
            return
        }
        defer { AuthorizationFree(authorization, []) }
        var right = AuthorizationItem(name: kAuthorizationRightExecute, valueLength: 0, value: nil, flags: 0)
        var rights = AuthorizationRights(count: 1, items: &right)
        let result = AuthorizationCopyRights(authorization, &rights, nil, [.interactionAllowed, .extendRights], nil)
        guard result == errAuthorizationSuccess else {
            message = "Administrator authorization was denied; \(item.label) was not changed."
            return
        }
        message = "Administrator authorization was granted, but ForestRoute has no privileged helper installed. \(item.label) was not changed."
    }
}
