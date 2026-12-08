import Darwin
import Foundation
import Testing
@testable import ForestRoute

@Test func scanExclusionsMatchDirectoryNamesAndSnapshots() {
    let disabled = ScanExclusions()
    let enabled = ScanExclusions(skipSnapshots: true, globs: ["node_modules", ".git", "build-?", "*.cache"])

    for name in ["node_modules", ".git", "build-7", "debug.cache"] {
        #expect(enabled.excludesDirectory(path: "/work/\(name)", name: name))
        #expect(!disabled.excludesDirectory(path: "/work/\(name)", name: name))
    }
    for path in ["/Volumes/com.apple.TimeMachine.localsnapshots", "/.MobileBackups", "/System/Volumes/Data/.timemachine"] {
        let name = String(path.split(separator: "/").last!)
        #expect(enabled.excludesDirectory(path: path, name: name))
        #expect(!disabled.excludesDirectory(path: path, name: name))
    }
    #expect(!enabled.excludesDirectory(path: "/work/build-10", name: "build-10"))
    #expect(!enabled.excludesDirectory(path: "/work/.timemachine", name: ".timemachine"))
    #expect(!enabled.excludesDirectory(path: "/work/node_modules_backup", name: "node_modules_backup"))
}

@Test func scanExclusionsUseDatalessFlagsWithoutOpeningFile() {
    let flags = UInt32(SF_DATALESS)
    #expect(ScanExclusions(skipDataless: true).excludesPlaceholder(path: "/unavailable", flags: flags, isRegular: true))
    #expect(ScanExclusions(skipDataless: false).excludesPlaceholder(path: "/unavailable", flags: flags, isRegular: true))
    #expect(!ScanExclusions(skipDataless: true).excludesPlaceholder(path: "/unavailable", flags: 0, isRegular: false))
}

@Test func onlineOnlyFixtureDoesNotNeedALiveCloudProvider() {
    #expect(ScanExclusions.isOnlineOnly(
        flags: 0, isRegular: true, isUbiquitous: true, downloadingStatus: .notDownloaded
    ))
    #expect(!ScanExclusions.isOnlineOnly(
        flags: 0, isRegular: true, isUbiquitous: true, downloadingStatus: .current
    ))
}

@Test func scanExclusionsMatchCloudProvidersAndLegacyHomes() {
    let home = "/Users/fixture"
    let exclusions = ScanExclusions()
    for path in [
        "\(home)/Library/Mobile Documents/com~apple~CloudDocs/file",
        "\(home)/Library/CloudStorage/Dropbox/Work/file",
        "\(home)/Library/CloudStorage/GoogleDrive-account/file",
        "\(home)/Library/CloudStorage/OneDrive-Org/file",
        "\(home)/Library/CloudStorage/Box File Provider/file",
        "\(home)/Library/CloudStorage/AcmeProvider/file",
        "\(home)/Dropbox/file", "\(home)/Google Drive/file", "\(home)/OneDrive/file", "\(home)/Box/file",
    ] {
        #expect(exclusions.excludesCloudLocation(path: path, homePath: home))
    }
    #expect(!exclusions.excludesCloudLocation(path: "\(home)/Library/CloudStorage", homePath: home))
    #expect(!exclusions.excludesCloudLocation(path: "\(home)/Documents/Dropbox notes", homePath: home))
}

@Test func cloudProviderSettingsAreIndependentAndPartOfExclusionsValue() {
    let home = "/Users/fixture"
    var exclusions = ScanExclusions(excludeDropbox: false, excludeOtherFileProviders: false)
    #expect(!exclusions.excludesCloudLocation(path: "\(home)/Library/CloudStorage/Dropbox/file", homePath: home))
    #expect(!exclusions.excludesCloudLocation(path: "\(home)/Library/CloudStorage/Acme/file", homePath: home))
    #expect(exclusions.excludesCloudLocation(path: "\(home)/Library/CloudStorage/OneDrive/file", homePath: home))
    let defaultValue = exclusions
    exclusions.excludeOneDrive = false
    #expect(defaultValue != exclusions)
}

@Test func cloudSettingsDefaultToEnabled() {
    let suite = "ForestRoute.ScanExclusionsTests.\(UUID().uuidString)"
    let defaults = try! #require(UserDefaults(suiteName: suite))
    defer { defaults.removePersistentDomain(forName: suite) }
    let exclusions = ScanExclusions.current(defaults: defaults)
    #expect(exclusions.excludeCloudStorage)
    #expect(exclusions.excludeICloudDrive)
    #expect(exclusions.excludeOtherFileProviders)
}
