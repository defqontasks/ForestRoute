import Foundation
import Testing
@testable import ForestRoute

@Suite struct DeleteRiskTests {
    private let context = DeleteRiskContext(
        homeDirectoryURL: URL(filePath: "/Users/Sam/"),
        runningAppBundlePath: "/Applications/ForestRoute.app/"
    )

    @Test(arguments: [
        "/", "/System/", "/sYsTeM/Library/CoreServices", "/bin/ls", "/sbin/mount",
        "/usr/bin/tool", "/private/var/db/store.tmp", "/private/etc/hosts", "/etc/passwd",
        "/var/db", "/dev/null", "/cores/123", "/Volumes/Other/System/Library",
        "/Volumes/Other", "/Library/Frameworks/Foo", "/Library/Extensions/Foo",
        "/Library/Apple", "/Library/Preferences/SystemConfiguration/preferences.plist",
        "/Library/Keychains", "/Library/Security", "/Library/CoreMediaIO", "/Library/Filesystems",
        "/Applications/ForestRoute.app/Contents/MacOS/ForestRoute", "/Users/Sam/",
        "/Users/Sam/Library/Keychains", "/Users/Sam/Library/Mail/trace.log", "/Users/Sam/Library/Messages",
        "/Users/Sam/Library/Mobile Documents", "/Users/Sam/Library/Photos", "/Users/Sam/Library/Calendars",
        "/Users/Sam/Library/Application Support/AddressBook", "/Users/Sam/Library/Safari",
        "/Users/Sam/Library/Accounts", "/Users/Sam/Pictures/Family.PHOTOSLIBRARY/database",
        "/System/Volumes/Data/Users/Sam/Library/Mail",
    ])
    func dangerPaths(_ path: String) {
        expectRisk(.danger, at: path)
    }

    @Test(arguments: [
        "/usr/local/", "/usr/local/bin/tool.log", "/opt/homebrew", "/Library/Audio",
        "/Users/Sam/Library/Application Support", "/Users/Sam/Library/Preferences/com.apple.finder.plist",
        "/Users/Sam/.ssh", "/Users/Sam/.zshrc", "/Users/Sam/.config/settings",
        "/Users/Sam/Documents", "/Users/Sam/Desktop", "/Users/Sam/Pictures", "/Users/Sam/Music",
        "/Users/Sam/Movies", "/Users/Sam/Downloads", "/Users/Sam/Old Tools/Example.app",
        "/Users/Sam/Music/Collection.musiclibrary", "/Users/Sam/Pictures/Photos Library",
    ])
    func cautionPaths(_ path: String) {
        expectRisk(.caution, at: path)
    }

    @Test(arguments: [
        "/Users/Sam/Library/Caches/com.example", "/Library/Caches/com.example",
        "/Users/Sam/Library/Logs/com.example", "/private/var/folders/a/b",
        "/var/folders/a/b", "/Users/Sam/.Trash/report", "/Users/Sam/Library/Developer/Xcode/DerivedData",
        "/Users/Sam/Projects/site/node_modules/pkg", "/Users/Sam/Projects/package/.build",
        "/Users/Sam/Projects/workspace/DerivedData", "/Users/Sam/.build/output", "/Users/Sam/Documents/draft.txt",
        "/System-backup/check", "/usr/locality-backup/../../System-backup",
        "/Users/Samwise/Library/Mail", "/Users/Sam/Library/Caches/../Caches/cache",
    ])
    func safePaths(_ path: String) {
        expectRisk(.safe, at: path)
    }

    @Test(arguments: ["/Applications/Example.app", "/Users/Sam/Applications/Example.app"])
    func directAppsRecommendUninstalling(_ path: String) {
        let risk = expectRisk(.caution, at: path)
        #expect(risk.reason.contains("uninstaller"))
    }

    @Test func lookalikesAndFileTypes() {
        let risk = expectRisk(.caution, at: "/Applicationsx/Example.app")
        #expect(!risk.reason.contains("uninstaller"))
        expectRisk(.safe, at: "/Applicationsx/Example.app", isDirectory: false)
        expectRisk(.safe, at: "/Projects/node_modules", isDirectory: false)
        expectRisk(.safe, at: "/Users/Sam/Documents/report.log", isDirectory: false)
        expectRisk(.safe, at: "/Users/Sam/Documents/staging.tmp", isDirectory: false)
        expectRisk(.caution, at: "/Library/trace.log", isDirectory: true)
        expectRisk(.caution, at: "/Applications/ForestRoute.app.backup/Other.app")
        expectRisk(.danger, at: "/Users/Sam/Library/Mail/trace.log", isDirectory: false)
        expectRisk(.danger, at: "/usr/locality")
    }

    @Test func injectedSIPProtectionTakesPriorityOverCacheRules() {
        let url = URL(filePath: "/Library/Caches/protected")
        let context = DeleteRiskContext(
            homeDirectoryURL: context.homeDirectoryURL, isSIPProtected: { $0 == url }
        )
        let risk = DeleteRisk.classify(url: url, isDirectory: false, context: context)
        #expect(risk.level == .danger)
        #expect(risk.reason.contains("System Integrity Protection"))
    }

    @Test func classifiesSymlinkResolvedInput() throws {
        let fm = FileManager.default
        let dir = fm.temporaryDirectory.appending(path: UUID().uuidString)
        try fm.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: dir) }
        let link = dir.appending(path: "os-files")
        try fm.createSymbolicLink(at: link, withDestinationURL: URL(filePath: "/System"))
        let resolved = link.resolvingSymlinksInPath()
        #expect(expectRisk(.danger, at: resolved.path).reason.contains("macOS"))
        #expect(LocalDeleteRisk.current(for: DiskNode(url: link, isDirectory: false)).level == .danger)
    }

    @Test func dangerRequiresAcknowledgementAndExplicitConfirmation() {
        #expect(DeleteRiskLevel.safe < .caution)
        #expect(DeleteRiskLevel.caution < .danger)
        #expect(TrashConfirmation.initial(for: .safe)?.permits(.safe) == true)
        #expect(TrashConfirmation.initial(for: .safe)?.permits(.caution) == false)
        #expect(TrashConfirmation.initial(for: .caution)?.permits(.caution) == true)
        #expect(TrashConfirmation.initial(for: .caution)?.permits(.danger) == false)
        #expect(TrashConfirmation.initial(for: .danger) == nil)
        #expect(TrashConfirmation.dangerResponse(didConfirm: true, didAcknowledge: false) == nil)
        #expect(TrashConfirmation.dangerResponse(didConfirm: false, didAcknowledge: true) == nil)
        #expect(TrashConfirmation.dangerResponse(didConfirm: false, didAcknowledge: false) == nil)
        #expect(TrashConfirmation.dangerResponse(didConfirm: true, didAcknowledge: true)?.permits(.danger) == true)
    }

    @discardableResult
    private func expectRisk(
        _ level: DeleteRiskLevel, at path: String, isDirectory: Bool = true, sourceLocation: SourceLocation = #_sourceLocation
    ) -> DeleteRisk {
        let risk = DeleteRisk.classify(url: URL(filePath: path), isDirectory: isDirectory, context: context)
        #expect(risk.level == level, "\(path): \(risk.reason)", sourceLocation: sourceLocation)
        #expect(!risk.reason.isEmpty, sourceLocation: sourceLocation)
        return risk
    }
}
