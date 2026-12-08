import Foundation
import Testing
@testable import ForestRoute

private let home = "/Users/scan-fixture"
private let firmlinks = ScanPathPolicy.parseFirmlinks("/Users\tUsers\n/System/Library/Assets\tSystem/Library/Assets")

@Test func systemVolumeRootsRequireAnExplicitSelection() {
    for root in ["/", "/System", "/System/Volumes", "/system"] {
        let policy = ScanPathPolicy(rootPath: root, homePath: home, firmlinks: firmlinks)
        let parent = root == "/system" ? "/system/Volumes" : "/System/Volumes"
        for volume in ["Data", "Preboot", "VM", "Update", "xarts", "iSCPreboot", "Hardware", "Future"] {
            #expect(policy.decision(for: "\(parent)/\(volume)", fullDiskAccess: .available) == .exclude)
        }
        #expect(policy.decision(for: "\(parent)/Data\(home)/Desktop", fullDiskAccess: .likelyMissing) == .exclude)
        #expect(policy.decision(for: "/System/VolumesArchive", fullDiskAccess: .likelyMissing) == .scan)
    }

    let data = "/System/Volumes/Data"
    for root in [data, data + home, data + home + "/Desktop"] {
        let policy = ScanPathPolicy(rootPath: root, homePath: home, firmlinks: firmlinks)
        #expect(policy.decision(for: data + home + "/Desktop/item", fullDiskAccess: .likelyMissing) == .scan)
        #expect(policy.decision(for: "/System/Volumes/Preboot", fullDiskAccess: .available) == .exclude)
    }
}

@Test func protectedPathsRequireAccessOrAnExplicitSelection() {
    let unrelated = ScanPathPolicy(rootPath: "/System", homePath: home, firmlinks: firmlinks)
    let protected = [
        "Desktop", "Documents", "Downloads", "Pictures/Photos Library.photoslibrary", "Music", "Movies",
        "Library/Mobile Documents/com~apple~CloudDocs", "Library/Mail", "Library/Messages", "Library/Safari"
    ]
    for relativePath in protected {
        let path = home + "/" + relativePath
        #expect(unrelated.decision(for: path, fullDiskAccess: .likelyMissing) == .needsPermission)
        #expect(unrelated.decision(for: path, fullDiskAccess: .unknown) == .needsPermission)
        #expect(unrelated.decision(for: path, fullDiskAccess: .available) == .scan)
        for root in ["/", home, path, path + "/selected"] {
            let policy = ScanPathPolicy(rootPath: root, homePath: home, firmlinks: firmlinks)
            #expect(policy.decision(for: path + "/selected/item", fullDiskAccess: .likelyMissing) == .scan)
        }
    }
    #expect(unrelated.decision(for: home + "/Desktop Backup", fullDiskAccess: .likelyMissing) == .scan)
}

@Test func firmlinkBackingTreeIsCountedOnlyWhenPickedDirectly() async throws {
    let files = FileManager.default
    let fixture = files.temporaryDirectory.appending(path: UUID().uuidString, directoryHint: .isDirectory)
    defer { try? files.removeItem(at: fixture) }
    let system = fixture.appending(path: "System", directoryHint: .isDirectory)
    let volumes = system.appending(path: "Volumes", directoryHint: .isDirectory)
    let data = volumes.appending(path: "Data", directoryHint: .isDirectory)
    let logical = fixture.appending(path: "Users/scan-fixture/Desktop", directoryHint: .isDirectory)
    let backing = data.appending(path: "Users/scan-fixture/Desktop", directoryHint: .isDirectory)
    let otherVolume = volumes.appending(path: "Future", directoryHint: .isDirectory)
    for folder in [logical, backing, otherVolume] {
        try files.createDirectory(at: folder, withIntermediateDirectories: true)
        try Data([1]).write(to: folder.appending(path: "file"))
    }
    let scanner = DiskScanner(makePathPolicy: { root in
        ScanPathPolicy(rootPath: root, homePath: fixture.path + home, systemVolumesPath: volumes.path,
                       firmlinks: firmlinks)
    }, detectFullDiskAccess: {
        Issue.record("No FDA probe is needed for an explicitly selected path")
        return .likelyMissing
    })

    let systemTree = try await scanner.scan(rootURL: system) { progress in
        #expect(!progress.currentPath.hasPrefix(data.path))
    }
    #expect(systemTree.fileCount == 0)
    #expect(systemTree.children.first?.children.isEmpty == true)
    let rootTree = try await scanner.scan(rootURL: fixture)
    #expect(rootTree.fileCount == 1)
    let dataTree = try await scanner.scan(rootURL: data)
    #expect(dataTree.fileCount == 1)
}

@Test func protectedPathOutsideSelectionUsesSkippedFolderMachinery() async throws {
    let files = FileManager.default
    let fixture = files.temporaryDirectory.appending(path: UUID().uuidString, directoryHint: .isDirectory)
    defer { try? files.removeItem(at: fixture) }
    let desktop = fixture.appending(path: "Desktop", directoryHint: .isDirectory)
    try files.createDirectory(at: desktop, withIntermediateDirectories: true)
    try Data([1]).write(to: desktop.appending(path: "file"))
    // Simulate reaching a protected directory through an alias outside the chosen logical root.
    var scanner = DiskScanner(makePathPolicy: { _ in
        ScanPathPolicy(rootPath: "/System", homePath: fixture.path)
    }, detectFullDiskAccess: { .likelyMissing })
    let denied = try await scanner.scanWithSummary(rootURL: fixture)
    #expect(denied.skippedCount == 1)
    #expect(denied.root.children.first?.isAccessible == false)
    #expect(denied.root.fileCount == 0)

    scanner.detectFullDiskAccess = { .available }
    let allowed = try await scanner.scanWithSummary(rootURL: fixture)
    #expect(allowed.skippedCount == 0)
    #expect(allowed.root.fileCount == 1)
}
