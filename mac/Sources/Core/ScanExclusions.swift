import Darwin
import Foundation

struct ScanExclusions: Codable, Equatable, Sendable {
    static let datalessKey = "scan.skipDataless"
    static let snapshotsKey = "scan.skipSnapshots"
    static let globsEnabledKey = "scan.enableGlobs"
    static let globsKey = "scan.globs"
    static let cloudStorageKey = "scan.excludeCloudStorage"
    static let iCloudDriveKey = "scan.excludeCloudStorage.iCloudDrive"
    static let dropboxKey = "scan.excludeCloudStorage.dropbox"
    static let googleDriveKey = "scan.excludeCloudStorage.googleDrive"
    static let oneDriveKey = "scan.excludeCloudStorage.oneDrive"
    static let boxKey = "scan.excludeCloudStorage.box"
    static let otherFileProvidersKey = "scan.excludeCloudStorage.otherFileProviders"
    static let legacyCloudLocationsKey = "scan.excludeCloudStorage.legacyLocations"
    static let exampleGlobs = "node_modules\n.git"

    var skipDataless = false
    var skipSnapshots = false
    var globs: [String] = []
    var excludeCloudStorage = true
    var excludeICloudDrive = true
    var excludeDropbox = true
    var excludeGoogleDrive = true
    var excludeOneDrive = true
    var excludeBox = true
    var excludeOtherFileProviders = true
    var excludeLegacyCloudLocations = true

    static func current(defaults: UserDefaults = .standard) -> Self {
        let patterns = defaults.string(forKey: globsKey) ?? exampleGlobs
        return Self(
            skipDataless: defaults.bool(forKey: datalessKey),
            skipSnapshots: defaults.bool(forKey: snapshotsKey),
            globs: defaults.bool(forKey: globsEnabledKey)
                ? Array(Set(patterns.split(whereSeparator: \.isNewline)
                    .map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty })).sorted()
                : [],
            excludeCloudStorage: enabledByDefault(cloudStorageKey, defaults: defaults),
            excludeICloudDrive: enabledByDefault(iCloudDriveKey, defaults: defaults),
            excludeDropbox: enabledByDefault(dropboxKey, defaults: defaults),
            excludeGoogleDrive: enabledByDefault(googleDriveKey, defaults: defaults),
            excludeOneDrive: enabledByDefault(oneDriveKey, defaults: defaults),
            excludeBox: enabledByDefault(boxKey, defaults: defaults),
            excludeOtherFileProviders: enabledByDefault(otherFileProvidersKey, defaults: defaults),
            excludeLegacyCloudLocations: enabledByDefault(legacyCloudLocationsKey, defaults: defaults)
        )
    }

    private static func enabledByDefault(_ key: String, defaults: UserDefaults) -> Bool {
        defaults.object(forKey: key) as? Bool ?? true
    }

    func excludesDirectory(path: String, name: String) -> Bool {
        if excludesCloudLocation(path: path) { return true }
        if skipSnapshots {
            if name == ".MobileBackups" { return true }
            if path == "/Volumes/com.apple.TimeMachine.localsnapshots" { return true }
            if path.hasPrefix("/System/Volumes/"), name == ".timemachine" { return true }
        }
        return globs.contains { fnmatch($0, name, 0) == 0 }
    }

    func excludesPlaceholder(path: String, flags: UInt32, isRegular: Bool) -> Bool {
        // Never inspect contents of a remote placeholder: a provider may download it.
        if flags & UInt32(SF_DATALESS) != 0 { return true }
        guard isRegular else { return false }
        // Resource values only query metadata. Never open file contents or request a download.
        let values = try? URL(filePath: path).resourceValues(
            forKeys: [.isUbiquitousItemKey, .ubiquitousItemDownloadingStatusKey]
        )
        return Self.isOnlineOnly(
            flags: flags, isRegular: isRegular, isUbiquitous: values?.isUbiquitousItem == true,
            downloadingStatus: values?.ubiquitousItemDownloadingStatus
        )
    }

    /// Pure so fixtures can cover provider metadata without mounting a cloud account.
    static func isOnlineOnly(
        flags: UInt32, isRegular: Bool, isUbiquitous: Bool,
        downloadingStatus: URLUbiquitousItemDownloadingStatus?
    ) -> Bool {
        flags & UInt32(SF_DATALESS) != 0 ||
            (isRegular && isUbiquitous && downloadingStatus == .notDownloaded)
    }

    func excludesCloudLocation(path: String, homePath: String = FileManager.default.homeDirectoryForCurrentUser.path) -> Bool {
        guard excludeCloudStorage else { return false }
        let normalized = URL(filePath: path).standardizedFileURL.path
        let home = URL(filePath: homePath).standardizedFileURL.path
        let library = DirectoryEntries.childPath(home, "Library")
        if excludeICloudDrive, isEqualOrDescendant(normalized, of: DirectoryEntries.childPath(library, "Mobile Documents")) { return true }
        let cloudStorage = DirectoryEntries.childPath(library, "CloudStorage")
        if isEqualOrDescendant(normalized, of: cloudStorage) {
            let remainder = normalized.dropFirst(cloudStorage.count).trimmingCharacters(in: CharacterSet(charactersIn: "/"))
            guard let provider = remainder.split(separator: "/").first.map(String.init) else { return false }
            return excludesProvider(named: provider)
        }
        guard excludeLegacyCloudLocations else { return false }
        let remainder = normalized.dropFirst(home.count).trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        guard let legacy = remainder.split(separator: "/").first.map(String.init) else { return false }
        return excludesProvider(named: legacy, other: false)
    }

    private func excludesProvider(named provider: String, other: Bool = true) -> Bool {
        let name = provider.lowercased()
        if name.contains("dropbox") { return excludeDropbox }
        if name.contains("google") { return excludeGoogleDrive }
        if name.contains("onedrive") { return excludeOneDrive }
        if name == "box" || name.contains("box file provider") { return excludeBox }
        return other && excludeOtherFileProviders
    }

    private func isEqualOrDescendant(_ path: String, of root: String) -> Bool {
        path == root || path.hasPrefix(root + "/")
    }
}
