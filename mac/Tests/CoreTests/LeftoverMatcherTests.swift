import Foundation
import Testing
@testable import ForestRoute

struct LeftoverMatcherTests {
    private static let installed = [
        InstalledApp(
            bundleID: "Com.Acme.PaintBox", name: "Paint Box",
            path: URL(filePath: "/Applications/Paint Studio.app"), alternateNames: ["PaintBox Pro"]
        ),
        InstalledApp(bundleID: nil, name: "Local Notes", path: URL(filePath: "/Users/test/Applications/Notes Local.app")),
        InstalledApp(bundleID: "org.sample.Reader", name: "Sample Reader", path: URL(filePath: "/Applications/Sample Reader.app")),
    ]

    @Test(arguments: [
        "com.acme.paintbox", "COM.ACME.PAINTBOX.PLIST", "com.acme.paintbox.helper",
        "com.acme.paintbox.extension.share", "com.acme.paintbox.savedState",
        "com.acme.paintbox.binarycookies", "group.com.acme.paintbox",
        "ABCDE12345.com.acme.paintbox", "group.ABCDE12345.com.acme.paintbox.helper.plist",
        "ABCDE12345.group.com.acme.paintbox", "group.abcde12345.com.acme.paintbox",
        "PAINT-BOX", "Paint Studio", "PAINTBOX PRO", "local-notes", "notes local",
        "org.sample.Reader.someComponent", "com.apple.uninstalled", "group.com.apple.cache",
        "ABCDE12345.com.apple.myapp", "CloudKit", "CrashReporter", "Metadata",
        "MobileSync", "Address-Book.plist", "Sync Services.savedState", "Dock", "Safari",
        "SystemConfiguration", "Google", "GeoServices", "com.microsoft.autoupdate.helper",
        "regid.1986-12.com.adobe", "UBF8T346G9.Office", ".com.unknown.app", "   ",
    ])
    func excludesInstalledAndSharedEntries(_ name: String) {
        let groups = LeftoverMatcher.match(installedApps: Self.installed, candidates: [candidate(name)])
        #expect(groups.isEmpty)
    }

    @Test(arguments: [
        ("com.other.DraftPad", LeftoverGroup.Confidence.high),
        ("org.misc.desk-planner.plist", .high),
        ("net.example.video.savedState", .high),
        ("com.acme.draw", .medium),
        ("com.acme.paintbox2", .medium),
        ("org.sample.ReaderPro.extension", .medium),
        ("Draft Pad", .medium),
        ("XY", .low),
        ("A B", .low),
        ("Firefox", .low),
        ("Common Runtime", .low),
        ("com.other.shared", .low),
        ("com.other.runtime.framework", .low),
    ])
    func assignsConfidence(_ fixture: (String, LeftoverGroup.Confidence)) throws {
        let groups = LeftoverMatcher.match(installedApps: Self.installed, candidates: [candidate(fixture.0)])
        let group = try #require(groups.first)
        #expect(groups.count == 1)
        #expect(group.confidence == fixture.1)
        #expect(!group.reasons.isEmpty)
    }

    @Test func groupsBundleIDAndComponentsAcrossDomainsAndLocations() throws {
        let paths = [
            candidate("com.other.DraftPad", kind: .applicationSupport),
            candidate("Com.Other.DraftPad.plist", kind: .preferences, domain: .system),
            candidate("COM.OTHER.DRAFTPAD.savedState", kind: .savedState),
            candidate("group.ABCDE12345.com.other.draftpad", kind: .groupContainers),
            candidate("com.other.draftpad.helper.login", kind: .launchAgents),
            candidate("com.other.DraftPad.binarycookies", kind: .httpStorages),
            candidate("Draft Pad", kind: .caches),
            candidate("ABCDE12345.Draft Pad", kind: .groupContainers),
        ]
        let groups = LeftoverMatcher.match(installedApps: Self.installed, candidates: paths)
        let group = try #require(groups.first)
        #expect(groups.count == 1)
        #expect(group.displayName == "Draft Pad")
        #expect(group.guessedBundleID == "com.other.draftpad")
        #expect(group.vendor == "com.other")
        #expect(group.confidence == .high)
        #expect(Set(group.members.map(\.url)) == Set(paths.map(\.url)))
        #expect(group.reasons.count == 2)
    }

    @Test func groupsNameVariants() throws {
        let paths = [candidate("Draft Pad"), candidate("draft-pad.plist", kind: .preferences)]
        let groups = LeftoverMatcher.match(installedApps: [], candidates: paths)
        let group = try #require(groups.first)
        #expect(groups.count == 1)
        #expect(group.members.count == 2)
        #expect(group.guessedBundleID == nil)
        #expect(group.vendor == nil)
    }

    @Test func keepsPlainNameSeparateWhenMultipleVendorsMatch() {
        let paths = [candidate("Draft Pad"), candidate("com.one.DraftPad"), candidate("com.two.draftpad")]
        let groups = LeftoverMatcher.match(installedApps: [], candidates: paths)
        #expect(groups.count == 3)
    }

    @Test func keepsDistinctDottedProductsSeparate() {
        let paths = [candidate("com.example.editor.free"), candidate("com.example.editor.pro")]
        let groups = LeftoverMatcher.match(installedApps: [], candidates: paths)
        #expect(groups.count == 2)
    }

    @Test func ignoresHiddenURLWithVisibleCandidateName() {
        let hidden = LeftoverCandidate(url: URL(filePath: "/Library/Caches/.hidden"), name: "Draft Pad", kind: .caches, domain: .system)
        #expect(LeftoverMatcher.match(installedApps: [], candidates: [hidden]).isEmpty)
    }

    private func candidate(
        _ name: String, kind: LeftoverCandidate.LocationKind = .caches, domain: LeftoverCandidate.Domain = .user
    ) -> LeftoverCandidate {
        let root = domain == .user ? "/Users/test/Library" : "/Library"
        return LeftoverCandidate(url: URL(filePath: "\(root)/\(kind.rawValue)/\(name)"), name: name, kind: kind, domain: domain)
    }
}
