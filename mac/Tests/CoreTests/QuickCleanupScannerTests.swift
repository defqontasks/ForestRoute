import Darwin
import Foundation
import Testing
@testable import ForestRoute

struct QuickCleanupScannerTests {
    private struct Fixture {
        let home = FileManager.default.temporaryDirectory.resolvingSymlinksInPath()
            .appending(path: UUID().uuidString, directoryHint: .isDirectory)
        let now = Date(timeIntervalSince1970: 1_767_225_600) // 2026-01-01 UTC
        var scanner: QuickCleanupScanner { QuickCleanupScanner(home: home, now: now) }

        func directory(_ path: String) throws -> URL {
            let url = home.appending(path: path, directoryHint: .isDirectory)
            try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
            return url
        }

        @discardableResult
        func file(_ path: String, daysOld: Double? = nil) throws -> URL {
            let url = home.appending(path: path)
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try Data(repeating: 42, count: 8192).write(to: url)
            if let daysOld { try setAge(daysOld, of: url) }
            return url
        }

        func setAge(_ days: Double, of url: URL) throws {
            try FileManager.default.setAttributes([.modificationDate: now - days * 86_400], ofItemAtPath: url.path)
        }

        func classify(_ url: URL, _ isDirectory: Bool) -> DeleteRisk {
            DeleteRisk.classify(url: url, isDirectory: isDirectory, context: .init(homeDirectoryURL: home))
        }

        func run() throws -> QuickCleanupScan { try scanner.scan(classify: classify) }

        func cleanUp() { try? FileManager.default.removeItem(at: home) }
    }

    @Test func cachesExcludeAppleAndSymlinks() throws {
        let fixture = Fixture()
        defer { fixture.cleanUp() }
        let included = try fixture.file("Library/Caches/org.example/cache")
        try fixture.file("Library/Caches/COM.APPLE.example/cache")
        let linked = try fixture.directory("Documents")
        try FileManager.default.createSymbolicLink(
            at: fixture.home.appending(path: "Library/Caches/redirect"), withDestinationURL: linked
        )
        let candidates = try fixture.run().candidates
        let item = try #require(candidates.first)
        #expect(candidates.count == 1)
        #expect(item.url.path == included.deletingLastPathComponent().path)
        #expect(item.bytes > 0)
        #expect(item.risk.level == .safe)
    }

    @Test(arguments: [QuickCleanupKind.derivedData, .deviceSupport])
    func developmentLocationsListDirectories(_ kind: QuickCleanupKind) throws {
        let fixture = Fixture()
        defer { fixture.cleanUp() }
        try fixture.file("\(kind.path)/Build/sized-file")
        try fixture.file("\(kind.path)/loose-file")
        let result = try fixture.run()
        let item = try #require(result.candidates.first)
        #expect(result.candidates.count == 1)
        #expect(item.kind == kind)
        #expect(item.name == "Build")
        #expect(item.bytes > 0)
        #expect(item.risk.level == (kind == .derivedData ? .safe : .caution))
    }

    @Test func archivesUseDatedFoldersAndFallBackToModificationDate() throws {
        let fixture = Fixture()
        defer { fixture.cleanUp() }
        let root = QuickCleanupKind.archives.path
        try fixture.file("\(root)/2025-08-01/Old.xcarchive/Info.plist")
        try fixture.file("\(root)/2025-12-31/New.xcarchive/Info.plist")
        try fixture.file("\(root)/2025-08-01/NotAnArchive/data")
        let looseArchive = try fixture.directory("\(root)/Loose.xcarchive")
        try fixture.setAge(91, of: looseArchive)
        let candidates = try fixture.run().candidates
        #expect(Set(candidates.map(\.name)) == ["Old.xcarchive", "Loose.xcarchive"])
        #expect(candidates.allSatisfy { $0.risk.level == .caution })
    }

    @Test func backupsUseDeviceMetadataAndFallBackToModificationDate() throws {
        let fixture = Fixture()
        defer { fixture.cleanUp() }
        let root = QuickCleanupKind.backups.path
        let backupDate = fixture.now - 100 * 86_400
        let named = try fixture.directory("\(root)/device-id")
        let recent = try fixture.directory("\(root)/recent")
        for (folder, date) in [(named, backupDate), (recent, fixture.now)] {
            let data = try PropertyListSerialization.data(
                fromPropertyList: ["Device Name": "An iPad", "Last Backup Date": date], format: .xml, options: 0
            )
            try data.write(to: folder.appending(path: "Info.plist"))
        }
        try fixture.setAge(150, of: recent)
        let unnamed = try fixture.directory("\(root)/other-id")
        try fixture.file("\(root)/other-id/Info.plist")
        try fixture.setAge(100, of: unnamed)

        let candidates = try fixture.run().candidates
        #expect(Set(candidates.map(\.name)) == ["An iPad", "other-id"])
        #expect(candidates.allSatisfy { $0.date == backupDate && $0.risk.level == .caution })
    }

    @Test func downloadsAreStrictlyOlderThanNinetyDays() throws {
        let fixture = Fixture()
        defer { fixture.cleanUp() }
        try fixture.file("Downloads/old.zip", daysOld: 91)
        try fixture.file("Downloads/boundary.zip", daysOld: 90)
        try fixture.file("Downloads/recent.zip", daysOld: 89)
        try fixture.file("Downloads/old-folder/content")
        let folder = fixture.home.appending(path: "Downloads/old-folder", directoryHint: .isDirectory)
        try fixture.setAge(95, of: folder)
        let result = try fixture.run()
        #expect(Set(result.candidates.map(\.name)) == ["old.zip", "old-folder"])
        #expect(result.candidates.allSatisfy { $0.risk.level == .caution })
    }

    @Test func trashIsMeasuredSeparatelyAndMissingLocationsAreQuiet() throws {
        let fixture = Fixture()
        defer { fixture.cleanUp() }
        _ = try fixture.directory(".")
        let empty = try fixture.run()
        #expect(empty.trashBytes == 0)
        #expect(empty.issues.isEmpty)

        try fixture.file(".Trash/trashed")
        try fixture.file("Library/Caches/example")
        let result = try fixture.run()
        #expect((result.trashBytes ?? 0) > 0)
        #expect(result.candidates.count == 1)
        #expect(result.reclaimableBytes == result.candidates.first?.bytes)
        #expect(!result.trashSizeIsIncomplete)
    }

    @Test func reportsPermissionDenialAndRejectsRedirectedLocations() throws {
        let fixture = Fixture()
        defer { fixture.cleanUp() }
        let downloads = try fixture.directory("Downloads")
        try fixture.file("Downloads/old.zip", daysOld: 91)
        #expect(chmod(downloads.path, 0) == 0)
        defer { _ = chmod(downloads.path, 0o700) }
        let library = try fixture.directory("Library")
        let alternate = try fixture.directory("alternate")
        try fixture.file("alternate/cache")
        try FileManager.default.createSymbolicLink(at: library.appending(path: "Caches"), withDestinationURL: alternate)
        let result = try fixture.run()
        #expect(result.candidates.isEmpty)
        #expect(result.issues.contains { $0.path == downloads.path && $0.permissionDenied })
        #expect(result.issues.contains { $0.path == library.appending(path: "Caches").path })
    }

    @Test func removalValidationRequiresCurrentIdentityAndRiskConfirmation() throws {
        let fixture = Fixture()
        defer { fixture.cleanUp() }
        let url = try fixture.file("Downloads/old.zip", daysOld: 91)
        let result = try fixture.run()
        let item = try #require(result.candidates.first)
        try fixture.scanner.validateForTrash(item, confirmation: .confirmedCaution, classify: fixture.classify)
        #expect(throws: CocoaError.self) {
            try fixture.scanner.validateForTrash(item, confirmation: .confirmedSafe, classify: fixture.classify)
        }
        #expect(throws: CocoaError.self) {
            try fixture.scanner.validateForTrash(item, confirmation: .confirmedCaution) { _, _ in
                DeleteRisk(level: .danger, reason: "Protected fixture")
            }
        }
        try fixture.setAge(92, of: url)
        #expect(throws: CocoaError.self) {
            try fixture.scanner.validateForTrash(item, confirmation: .confirmedCaution, classify: fixture.classify)
        }
        #expect(FileManager.default.fileExists(atPath: url.path))
    }
}
