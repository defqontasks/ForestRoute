import Foundation

struct InstalledAppsScanner {
    let home: URL
    let systemRoot: URL
    let workspace: any ApplicationWorkspace

    struct Inventory {
        var apps: [InstalledApp] = []
        var skipped: [SkippedLeftoverLocation] = []
        fileprivate var visitedBundles: Set<URL> = []
    }

    func scan() throws -> Inventory {
        let roots = [
            systemRoot.appending(path: "Applications"),
            systemRoot.appending(path: "Applications/Utilities"),
            home.appending(path: "Applications"),
            systemRoot.appending(path: "System/Applications"),
            systemRoot.appending(path: "System/Applications/Utilities"),
        ]
        var inventory = Inventory(apps: workspace.runningApplications())
        let explicitRoots = Set(roots.map(\.standardizedFileURL))
        for root in roots {
            try visit(root, includeSubfolders: true)
        }
        return inventory

        func visit(_ folder: URL, includeSubfolders: Bool) throws {
            try Task.checkCancellation()
            let children: [URL]
            do {
                children = try FileManager.default.contentsOfDirectory(
                    at: folder, includingPropertiesForKeys: [.isDirectoryKey, .isSymbolicLinkKey]
                )
            } catch {
                if let issue = SkippedLeftoverLocation.readFailure(at: folder, error: error) {
                    inventory.skipped.append(issue)
                }
                return
            }
            for child in children {
                try Task.checkCancellation()
                if child.pathExtension.lowercased() == "app" {
                    try readApplication(at: child, into: &inventory)
                } else if includeSubfolders, !explicitRoots.contains(child.standardizedFileURL) {
                    do {
                        let values = try child.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey])
                        if values.isDirectory == true, values.isSymbolicLink != true {
                            try visit(child, includeSubfolders: false)
                        }
                    } catch {
                        try Task.checkCancellation()
                        if let issue = SkippedLeftoverLocation.readFailure(at: child, error: error) {
                            inventory.skipped.append(issue)
                        }
                    }
                }
            }
        }
    }

    func addRegisteredApps(for candidates: [LeftoverCandidate], to inventory: inout Inventory) throws {
        var knownIDs = Set(inventory.apps.compactMap { $0.bundleID?.lowercased() })
        for id in LeftoverMatcher.lookupBundleIDs(for: candidates, installedApps: inventory.apps).sorted() {
            try Task.checkCancellation()
            guard !knownIDs.contains(id.lowercased()),
                  let url = workspace.applicationURL(forBundleID: id) else { continue }
            try readApplication(at: url, into: &inventory)
            // The registration itself is evidence even if the app's plist cannot be read.
            inventory.apps.append(InstalledApp(bundleID: id, name: url.deletingPathExtension().lastPathComponent, path: url))
            knownIDs.insert(id.lowercased())
        }
    }

    private static let embeddedExtensions: Set<String> = [
        "app", "appex", "bundle", "docktileplugin", "framework", "loginitem", "plugin", "xpc",
    ]

    private func readApplication(at url: URL, into inventory: inout Inventory) throws {
        let resolved = url.resolvingSymlinksInPath().standardizedFileURL
        let app = readBundle(at: url, skipped: &inventory.skipped)
        inventory.apps.append(app)
        guard inventory.visitedBundles.insert(resolved).inserted else { return }
        let contents = resolved.appending(path: "Contents", directoryHint: .isDirectory)
        guard FileManager.default.fileExists(atPath: contents.path) else { return }

        var skipped: [SkippedLeftoverLocation] = []
        let keys: Set<URLResourceKey> = [.isDirectoryKey, .isSymbolicLinkKey]
        if let entries = FileManager.default.enumerator(
            at: contents, includingPropertiesForKeys: Array(keys),
            errorHandler: { url, error in
                if let issue = SkippedLeftoverLocation.readFailure(at: url, error: error) { skipped.append(issue) }
                return true
            }
        ) {
            for case let child as URL in entries {
                try Task.checkCancellation()
                guard Self.embeddedExtensions.contains(child.pathExtension.lowercased()),
                      let values = try? child.resourceValues(forKeys: keys),
                      values.isDirectory == true, values.isSymbolicLink != true else { continue }
                inventory.apps.append(readBundle(at: child, skipped: &inventory.skipped))
            }
        }
        inventory.skipped.append(contentsOf: skipped)
    }

    private func readBundle(at url: URL, skipped: inout [SkippedLeftoverLocation]) -> InstalledApp {
        let fallback = url.deletingPathExtension().lastPathComponent
        let plist = url.appending(path: "Contents/Info.plist")
        var info: [String: Any]?
        do {
            let data = try Data(contentsOf: plist)
            info = try PropertyListSerialization.propertyList(from: data, format: nil) as? [String: Any]
        } catch {
            if let issue = SkippedLeftoverLocation.readFailure(at: plist, error: error) { skipped.append(issue) }
        }
        // Flat and versioned bundles can keep Info.plist outside Contents.
        let metadata = info ?? Bundle(url: url)?.infoDictionary
        let names = ["CFBundleDisplayName", "CFBundleName", "CFBundleExecutable"]
            .compactMap { metadata?[$0] as? String }.filter { !$0.isEmpty }
        return InstalledApp(
            bundleID: metadata?["CFBundleIdentifier"] as? String, name: names.first ?? fallback,
            path: url, alternateNames: names
        )
    }
}
