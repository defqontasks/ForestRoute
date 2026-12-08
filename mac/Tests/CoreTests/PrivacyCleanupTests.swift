import Foundation
import Testing
@testable import ForestRoute

struct PrivacyCleanupTests {
    private struct Fixture {
        let home = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString, directoryHint: .isDirectory)

        func file(_ path: String, contents: Data = Data(repeating: 7, count: 4096)) throws -> URL {
            let url = home.appending(path: path)
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try contents.write(to: url)
            return url
        }

        func cleanUp() { try? FileManager.default.removeItem(at: home) }
    }

    @Test func previewsOnlySupportedBrowserPathsAndRejectsLinks() throws {
        let fixture = Fixture()
        defer { fixture.cleanUp() }
        let safariHistory = try fixture.file("Library/Safari/History.db")
        let chromeHistory = try fixture.file("Library/Application Support/Google/Chrome/Profile 1/History")
        _ = try fixture.file("Library/Application Support/Google/Chrome/Profile 1/History-wal")
        let outside = try fixture.file("outside")
        try FileManager.default.createDirectory(
            at: fixture.home.appending(path: "Library/Caches/Google", directoryHint: .isDirectory),
            withIntermediateDirectories: true
        )
        try FileManager.default.createSymbolicLink(
            at: fixture.home.appending(path: "Library/Caches/Google/Chrome"), withDestinationURL: outside
        )
        let scanner = PrivacyCleanupScanner(home: fixture.home)
        let result = try scanner.scan()
        #expect(result.items.contains { $0.url == safariHistory && $0.kind == .safariHistory })
        #expect(result.items.contains { $0.url == chromeHistory && $0.kind == .chromeHistory })
        #expect(!result.items.contains { $0.kind == .chromeCache })
        let valid = try #require(result.items.first { $0.url == safariHistory })
        try scanner.validate(valid)
        let forged = PrivacyCleanupItem(url: outside, kind: .safariHistory, bytes: 0, count: 1, incomplete: false,
                                        version: CleanupItemVersion(try DirectoryEntries.metadata(at: outside.path)))
        #expect(throws: CocoaError.self) { try scanner.validate(forged) }
    }

    @Test func secureDeleteOverwritesAndUnlinksFixtureFiles() throws {
        let fixture = Fixture()
        defer { fixture.cleanUp() }
        let file = try fixture.file("selected/cache", contents: Data("private".utf8))
        try SecureDelete.erase(file)
        #expect(!FileManager.default.fileExists(atPath: file.path))
        let folder = try fixture.file("selected-folder/nested", contents: Data("private".utf8)).deletingLastPathComponent()
        try SecureDelete.erase(folder)
        #expect(!FileManager.default.fileExists(atPath: folder.path))
    }
}
