import AppKit

protocol ApplicationWorkspace: Sendable {
    func applicationURL(forBundleID id: String) -> URL?
    func runningApplications() -> [InstalledApp]
}

struct SystemApplicationWorkspace: ApplicationWorkspace {
    func applicationURL(forBundleID id: String) -> URL? {
        NSWorkspace.shared.urlForApplication(withBundleIdentifier: id)
    }

    func runningApplications() -> [InstalledApp] {
        NSWorkspace.shared.runningApplications.compactMap { app in
            guard let path = app.bundleURL ?? app.executableURL else { return nil }
            let names = [app.localizedName, app.executableURL?.lastPathComponent].compactMap { $0 }
            return InstalledApp(
                bundleID: app.bundleIdentifier, name: names.first ?? path.lastPathComponent,
                path: path, alternateNames: names
            )
        }
    }
}
