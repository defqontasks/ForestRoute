import Foundation
import Testing
@testable import ForestRoute

struct LeftoverScannerTests {
    private struct Workspace: ApplicationWorkspace {
        var registrations: [String: URL] = [:]
        var running: [InstalledApp] = []

        func applicationURL(forBundleID id: String) -> URL? { registrations[id] }
        func runningApplications() -> [InstalledApp] { running }
    }

    @Test func inventoriesAppBundlesAndMeasuresOnlyOrphans() async throws {
        let files = FileManager.default
        let root = files.temporaryDirectory.appending(path: UUID().uuidString, directoryHint: .isDirectory)
        try files.createDirectory(at: root, withIntermediateDirectories: true)
        defer { try? files.removeItem(at: root) }
        let home = root.appending(path: "Home")
        let system = root.appending(path: "SystemRoot")
        let registeredPath = "External/Outside Search Roots.app"

        let apps = [
            ("Applications/Developer/Paint Studio.app", "com.acme.paint", "Paint Box"),
            ("Applications/Utilities/Network Helper.app", "com.acme.network", "Network Helper"),
            ("System/Applications/Utilities/Tools/Recorder.app", "com.acme.recorder", "Recorder"),
            ("Applications/Setapp/Setapp Pad.app", "com.acme.setapp-pad", "Setapp Pad"),
            ("Applications/Chat Client.app/Contents/Resources/tools/Tool CLI.app", "com.acme.tool.cli", "Chat Client"),
            ("Applications/Chat Client.app/Contents/Helpers/Helper.bundle", "com.acme.nested-helper", "Nested Helper"),
            ("Applications/Chat Client.app/Contents/Library/LoginItems/Chat Login.app", "com.acme.chat-login", "Chat Login"),
            ("Applications/Chat Client.app/Contents/Frameworks/Chat Framework.app", "com.acme.chat-framework", "Chat Framework"),
            ("Applications/Chat Client.app/Contents/XPCServices/Chat Service.xpc", "com.acme.chat-service", "Chat Service"),
            ("Applications/Chat Client.app/Contents/PlugIns/Chat Share.appex", "com.acme.chat-share", "Chat Share"),
            (registeredPath, "com.acme.RegisteredPad", "Registered Pad"),
        ]
        for (path, id, name) in apps {
            let contents = system.appending(path: path).appending(path: "Contents")
            try files.createDirectory(at: contents, withIntermediateDirectories: true)
            let plist = try PropertyListSerialization.data(
                fromPropertyList: [
                    "CFBundleIdentifier": id, "CFBundleDisplayName": name, "CFBundleName": name + " Pro",
                    "CFBundleExecutable": id == "com.acme.tool.cli" ? "embedded-tool" : name,
                ],
                format: .binary, options: 0
            )
            try plist.write(to: contents.appending(path: "Info.plist"))
        }
        let caches = home.appending(path: "Library/Caches")
        for path in [
            "com.acme.paint.helper", "Paint Box Pro", "com.acme.network", "com.acme.recorder", "Setapp Pad",
            "com.acme.tool.cli", "Embedded Tool", "Nested Helper", "com.acme.chat-login", "Chat Framework",
            "com.acme.chat-service", "Chat Share", "com.acme.RegisteredPad.helper", "Registered Pad",
            "com.acme.running-pad", "Running Exec", "Worker Process", ".hidden", "com.other.editor/nested",
        ] {
            try files.createDirectory(at: caches.appending(path: path), withIntermediateDirectories: true)
        }
        let support = home.appending(path: "Library/Application Support")
        let orphan = "Retired Tool"
        for name in ["Shell Pad", "Cask Pad", "Formula Pad", orphan] {
            try files.createDirectory(at: support.appending(path: name), withIntermediateDirectories: true)
        }
        let bin = home.appending(path: ".npm-global/bin")
        let executable = bin.appending(path: "shell-pad")
        try files.createDirectory(at: bin, withIntermediateDirectories: true)
        try Data().write(to: executable)
        try files.setAttributes([.posixPermissions: 0o755], ofItemAtPath: executable.path)
        // A file without execute permission must leave its matching folder flagged.
        try Data().write(to: bin.appending(path: "retired-tool"))
        for path in ["opt/homebrew/Caskroom/cask-pad", "usr/local/Cellar/formula-pad"] {
            try files.createDirectory(at: system.appending(path: path), withIntermediateDirectories: true)
        }
        let file = caches.appending(path: "com.other.editor/nested/data")
        try Data(repeating: 71, count: 4096).write(to: file)
        let preferenceDir = system.appending(path: "Library/Preferences")
        try files.createDirectory(at: preferenceDir, withIntermediateDirectories: true)
        let preference = preferenceDir.appending(path: "com.other.editor.plist")
        try Data(repeating: 72, count: 4096).write(to: preference)
        try Data().write(to: preferenceDir.appending(path: "Ignored document.txt"))
        // A location which exists but cannot be listed must be reported without failing the scan.
        try Data().write(to: home.appending(path: "Library/Logs"))

        let workspace = Workspace(
            registrations: ["com.acme.RegisteredPad": system.appending(path: registeredPath)],
            running: [InstalledApp(
                bundleID: "com.acme.running-pad", name: "Running Pad",
                path: system.appending(path: "External/Running Pad.app"), alternateNames: ["running-exec"]
            )]
        )
        let result = try await LeftoverScanner(
            home: home, systemRoot: system, workspace: workspace, processNames: { ["worker-process"] }
        ).scan()
        let group = try #require(result.groups.first { $0.group.guessedBundleID == "com.other.editor" })
        #expect(Set(result.groups.map { $0.group.displayName }) == ["Editor", orphan])
        #expect(group.group.guessedBundleID == "com.other.editor")
        #expect(Set(group.members.map { $0.candidate.domain }) == [.user, .system])
        #expect(group.members.count == 2)
        #expect(group.bytes > 0)
        #expect(group.members.allSatisfy { !$0.sizeIsIncomplete })
        #expect(result.skippedLocations.map { $0.url.lastPathComponent } == ["Logs"])
    }

    @Test func cancellingAtSizingStopsScan() async throws {
        let root = URL(filePath: "/nonexistent-forest-route-test-root", directoryHint: .isDirectory)
        await #expect(throws: CancellationError.self) {
            try await LeftoverScanner(home: root, systemRoot: root, workspace: Workspace(), processNames: { [] }).scan { progress in
                if case .sizing = progress {
                    withUnsafeCurrentTask { $0?.cancel() }
                }
            }
        }
    }
}
