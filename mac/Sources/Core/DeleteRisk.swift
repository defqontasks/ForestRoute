import Foundation

enum DeleteRiskLevel: Comparable, Sendable {
    case safe, caution, danger

    var title: String {
        switch self {
        case .safe: "Safe"
        case .caution: "Caution"
        case .danger: "Danger"
        }
    }
}

struct DeleteRiskContext: Sendable {
    let homeDirectoryURL: URL
    let runningAppBundlePath: String?
    let isSIPProtected: @Sendable (URL) -> Bool
    fileprivate let homePath: String
    fileprivate let appPath: String?

    init(
        homeDirectoryURL: URL,
        runningAppBundlePath: String? = nil,
        isSIPProtected: @escaping @Sendable (URL) -> Bool = { _ in false }
    ) {
        self.homeDirectoryURL = homeDirectoryURL
        self.runningAppBundlePath = runningAppBundlePath
        self.isSIPProtected = isSIPProtected
        homePath = DeleteRisk.normalizedPath(homeDirectoryURL.path)
        appPath = runningAppBundlePath.map(DeleteRisk.normalizedPath)
    }
}

struct DeleteRisk: Equatable, Sendable {
    let level: DeleteRiskLevel
    let reason: String

    private static let systemFolders = [
        "/system", "/bin", "/sbin", "/usr", "/private/etc", "/etc", "/private/var", "/var",
        "/dev", "/cores", "/volumes",
    ]
    private static let coreLibraryFolders = [
        "/library/frameworks", "/library/extensions", "/library/apple",
        "/library/preferences/systemconfiguration", "/library/keychains", "/library/security",
        "/library/coremediaio", "/library/filesystems",
    ]
    private static let personalLibraryFolders = [
        "/keychains", "/mail", "/messages", "/mobile documents", "/photos",
        "/application support/addressbook", "/calendars", "/safari", "/accounts",
    ]
    private static let personalFolders = ["documents", "desktop", "pictures", "music", "movies", "downloads"]
    private static let regenerableFolders: Set<String> = ["node_modules", ".build", "deriveddata"]
    private static let personalCleanupFolders = [
        "/library/caches", "/library/logs", "/.trash", "/library/developer/xcode/deriveddata",
    ]

    static func classify(url: URL, isDirectory: Bool, context: DeleteRiskContext) -> DeleteRisk {
        let path = normalizedPath(url.path)
        let home = context.homePath
        let homePath = relativePath(path, under: home)
        let components = path.split(separator: "/")
        let folders = isDirectory ? components[...] : components.dropLast()
        // Apply system-folder rules at the root of mounted volumes as well.
        let rootPath = components.first == "volumes" && components.count >= 2
            ? "/" + components.dropFirst(2).joined(separator: "/")
            : path

        if context.isSIPProtected(url) {
            return .init(level: .danger, reason: "Protected by macOS System Integrity Protection.")
        }
        if rootPath == "/" {
            return .init(level: .danger, reason: "This is the root of a volume.")
        }
        if path == home {
            return .init(level: .danger, reason: "This is your home folder and contains your personal data.")
        }
        if let bundlePath = context.appPath, contains(path, in: bundlePath) {
            return .init(level: .danger, reason: "This is the running ForestRoute app or part of its bundle.")
        }
        if let libraryPath = homePath.flatMap({ relativePath($0, under: "/library") }),
           personalLibraryFolders.contains(where: { contains(libraryPath, in: $0) }) {
            return .init(level: .danger, reason: "This holds personal data used by macOS or your apps.")
        }
        // Photo libraries hold originals, including when stored outside Pictures.
        if components.contains(where: { $0.hasSuffix(".photoslibrary") }) {
            return .init(level: .danger, reason: "This Photos library may contain your original photos and videos.")
        }
        if contains(rootPath, in: "/private/var/folders") || contains(rootPath, in: "/var/folders") {
            return .init(level: .safe, reason: "This is a macOS temporary files or caches location.")
        }
        if contains(rootPath, in: "/usr/local") {
            return .init(level: .caution, reason: "Locally installed tools and apps may depend on this.")
        }
        if rootPath == "/private" || systemFolders.contains(where: { contains(rootPath, in: $0) }) {
            return .init(level: .danger, reason: "Removing this system item may break macOS.")
        }
        if coreLibraryFolders.contains(where: { contains(rootPath, in: $0) }) {
            return .init(level: .danger, reason: "Removing this shared system component may break macOS or apps.")
        }
        if contains(rootPath, in: "/library/caches") ||
            homePath.map({ path in personalCleanupFolders.contains(where: { contains(path, in: $0) }) }) == true {
            return .init(level: .safe, reason: "This location holds caches, logs, build output or items already in Trash.")
        }
        if let bundle = folders.firstIndex(where: { $0.hasSuffix(".app") }) {
            let enclosingFolder = "/" + components.prefix(upTo: bundle).joined(separator: "/")
            let directlyInApplications = enclosingFolder == "/applications"
                || enclosingFolder == home + "/applications"
                || (components.first == "volumes" && bundle == 3 && components[2] == "applications")
            return .init(level: .caution, reason: directlyInApplications
                ? "Use the app’s uninstaller or drag its bundle to Trash from Finder."
                : "This is an app bundle or part of one. Removing it may break the app.")
        }
        if folders.contains(where: { $0.hasSuffix(".musiclibrary") || $0 == "photos library" }) {
            return .init(level: .caution, reason: "This library may contain personal media or app data.")
        }
        if let homePath {
            if homePath.hasPrefix("/library/preferences/com.apple.") {
                return .init(level: .caution, reason: "Removing this can reset macOS or Apple app preferences.")
            }
            if homePath.hasPrefix("/."), !contains(homePath, in: "/.build") {
                return .init(level: .caution, reason: "This hidden item may hold settings or credentials.")
            }
            if isDirectory && personalFolders.contains(where: { homePath == "/" + $0 }) {
                return .init(level: .caution, reason: "This personal folder may contain files you want to keep.")
            }
        }
        if contains(rootPath, in: "/opt") {
            return .init(level: .caution, reason: "Installed tools and apps may depend on this.")
        }
        if folders.contains(where: { regenerableFolders.contains(String($0)) }) {
            return .init(level: .safe, reason: "Dependencies or build output here can usually be regenerated.")
        }
        if !isDirectory, let name = components.last, name.hasSuffix(".log") || name.hasSuffix(".tmp") {
            return .init(level: .safe, reason: "This is a log or temporary file.")
        }
        if contains(rootPath, in: "/library") || homePath.map({ contains($0, in: "/library") }) == true {
            return .init(level: .caution, reason: "This Library item may contain settings or data used by apps.")
        }
        return .init(level: .safe, reason: "No known risk — your own files; make sure you don't need them")
    }

    private static func contains(_ path: String, in directory: String) -> Bool {
        path == directory || path.hasPrefix(directory + "/")
    }

    private static func relativePath(_ path: String, under directory: String) -> String? {
        guard contains(path, in: directory) else { return nil }
        return String(path.dropFirst(directory.count))
    }

    fileprivate static func normalizedPath(_ path: String) -> String {
        var components: [Substring] = []
        for component in path.lowercased().split(separator: "/") {
            switch component {
            case ".": continue
            case "..": _ = components.popLast()
            default: components.append(component)
            }
        }
        // The startup volume's Data mount is an alternate path to writable locations.
        if components.starts(with: ["system", "volumes", "data"]) {
            components.removeFirst(3)
        }
        return "/" + components.joined(separator: "/")
    }
}
