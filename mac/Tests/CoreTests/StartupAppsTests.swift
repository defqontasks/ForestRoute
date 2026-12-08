import Foundation
import Testing
@testable import ForestRoute

struct StartupAppsTests {
    @Test func parsesOnlyNonemptyLaunchPlistLabels() throws {
        let directory = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString, directoryHint: .isDirectory)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: directory) }

        let valid = directory.appending(path: "valid.plist")
        let empty = directory.appending(path: "empty.plist")
        let malformed = directory.appending(path: "malformed.plist")
        try plist(["Label": "com.example.agent"]).write(to: valid)
        try plist(["Label": ""]).write(to: empty)
        try Data("not a plist".utf8).write(to: malformed)

        #expect(LaunchPlistScanner.label(in: valid) == "com.example.agent")
        #expect(LaunchPlistScanner.label(in: empty) == nil)
        #expect(LaunchPlistScanner.label(in: malformed) == nil)
    }

    @Test func sortsStartupItemsAndApplicationsWithStablePathTieBreaks() {
        let root = URL(fileURLWithPath: "/fixtures")
        let items = [
            StartupItem(url: root.appending(path: "z.plist"), label: "Zulu", location: .userAgent, isLoaded: false),
            StartupItem(url: root.appending(path: "a.plist"), label: "Alpha", location: .systemAgent, isLoaded: true),
            StartupItem(url: root.appending(path: "b.plist"), label: "Alpha", location: .userAgent, isLoaded: true),
        ]
        #expect(StartupItemOrdering.sorted(items, by: .label).map(\.url.lastPathComponent) == ["a.plist", "b.plist", "z.plist"])
        #expect(StartupItemOrdering.sorted(items, by: .state).map(\.url.lastPathComponent) == ["a.plist", "b.plist", "z.plist"])

        let old = Date(timeIntervalSince1970: 10)
        let recent = Date(timeIntervalSince1970: 20)
        let apps = [
            StartupApplication(url: root.appending(path: "A.app"), name: "Atlas", size: 100, lastUsed: old),
            StartupApplication(url: root.appending(path: "Z.app"), name: "Zebra", size: 200, lastUsed: nil),
            StartupApplication(url: root.appending(path: "B.app"), name: "Beacon", size: 100, lastUsed: recent),
        ]
        #expect(StartupApplicationOrdering.sorted(apps, by: .size).map(\.name) == ["Zebra", "Atlas", "Beacon"])
        #expect(StartupApplicationOrdering.sorted(apps, by: .lastUsed).map(\.name) == ["Beacon", "Atlas", "Zebra"])
        #expect(StartupApplicationOrdering.sorted(apps, by: .path).map(\.name) == ["Atlas", "Beacon", "Zebra"])
    }

    private func plist(_ dictionary: [String: String]) throws -> Data {
        try PropertyListSerialization.data(fromPropertyList: dictionary, format: .xml, options: 0)
    }
}
