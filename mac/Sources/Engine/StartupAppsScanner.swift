import AppKit
import Foundation
import ServiceManagement

struct StartupAppsScanner {
    func scan() -> (startupItems: [StartupItem], apps: [StartupApplication]) {
        let home = FileManager.default.homeDirectoryForCurrentUser
        var startupItems = LaunchPlistScanner(home: home).scan()
        let loginURL = Bundle.main.bundleURL
        startupItems.append(StartupItem(url: loginURL, label: Bundle.main.bundleIdentifier ?? "ForestRoute", location: .loginItem, isLoaded: SMAppService.mainApp.status == .enabled))
        return (startupItems, installedApps())
    }

    private func installedApps() -> [StartupApplication] {
        let roots = ["/Applications", "/System/Applications", FileManager.default.homeDirectoryForCurrentUser.appending(path: "Applications").path]
        var seen = Set<String>()
        return roots.flatMap { root in
            (try? FileManager.default.contentsOfDirectory(atPath: root))?.compactMap { name in
                guard name.hasSuffix(".app") else { return nil }
                let url = URL(fileURLWithPath: root).appending(path: name).resolvingSymlinksInPath()
                guard seen.insert(url.path).inserted else { return nil }
                return StartupApplication(url: url)
            } ?? []
        }.sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }
}

struct StartupApplication: Identifiable, Sendable {
    let url: URL
    let name: String
    let size: Int64
    let lastUsed: Date?
    var id: URL { url }

    init(url: URL) {
        self.url = url
        let metadata = try? url.resourceValues(forKeys: [.contentAccessDateKey, .contentModificationDateKey, .totalFileAllocatedSizeKey, .fileAllocatedSizeKey])
        name = Bundle(url: url)?.object(forInfoDictionaryKey: "CFBundleDisplayName") as? String ?? url.deletingPathExtension().lastPathComponent
        size = Int64(metadata?.totalFileAllocatedSize ?? metadata?.fileAllocatedSize ?? 0)
        lastUsed = metadata?.contentAccessDate ?? metadata?.contentModificationDate
    }

    init(url: URL, name: String, size: Int64, lastUsed: Date?) {
        self.url = url
        self.name = name
        self.size = size
        self.lastUsed = lastUsed
    }
}
