import Foundation

/// Path decisions run on names from the parent listing, before per-entry metadata or descent.
struct ScanPathPolicy: Sendable {
    enum Decision {
        case scan
        case exclude
        case needsPermission
    }

    static let systemVolumes = "/System/Volumes"
    static let systemFirmlinks = parseFirmlinks(
        (try? String(contentsOfFile: "/usr/share/firmlinks", encoding: .utf8)) ?? ""
    )

    let rootPath: String
    private let homePath: String
    private let volumePrefix: String
    private let alternateVolumeCasing: Bool
    private let firmlinks: [String: String] // Paths relative to Data, mapped to their logical paths.

    init(rootPath: String, homePath: String, systemVolumesPath: String = Self.systemVolumes,
         firmlinks: [String: String] = [:]) {
        self.rootPath = rootPath
        self.homePath = homePath
        self.volumePrefix = systemVolumesPath + "/"
        self.firmlinks = firmlinks
        let foldedRoot = rootPath.lowercased()
        let foldedVolumes = systemVolumesPath.lowercased()
        alternateVolumeCasing = !Self.contains(systemVolumesPath, in: rootPath)
            && !Self.contains(rootPath, in: systemVolumesPath)
            && (Self.contains(foldedVolumes, in: foldedRoot) || Self.contains(foldedRoot, in: foldedVolumes))
    }

    private static let protectedHomePaths = [
        "Desktop", "Documents", "Downloads", "Pictures", "Music", "Movies",
        "Library/Mobile Documents", "Library/Mail", "Library/Messages", "Library/Safari"
    ]

    static func containsSystemVolumes(root: String) -> Bool {
        contains(systemVolumes.lowercased(), in: root.lowercased())
    }

    func decision(for path: String, fullDiskAccess: @autoclosure () -> FullDiskAccess) -> Decision {
        let isInRoot = Self.contains(path, in: rootPath)
        // Pruning the backing mounts keeps their APFS firmlink projections single-counted.
        if isSystemVolumePath(path), !(isSystemVolumePath(rootPath) && isInRoot) {
            return .exclude
        }
        if isInRoot { return .scan }

        let logicalPath = logicalPath(for: path)
        if Self.contains(logicalPath, in: logicalPathForRoot) { return .scan }
        guard logicalPath.hasPrefix(homePath + "/") else { return .scan }
        let relativePath = logicalPath.dropFirst(homePath.count + 1)
        if Self.protectedHomePaths.contains(where: { relativePath == $0 || relativePath.hasPrefix($0 + "/") }),
           fullDiskAccess() != .available {
            return .needsPermission
        }
        return .scan
    }

    func isFirmlink(_ path: String) -> Bool {
        firmlinks.values.contains(path)
    }

    private func isSystemVolumePath(_ path: String) -> Bool {
        path.hasPrefix(volumePrefix) ||
            (alternateVolumeCasing && path.range(of: volumePrefix, options: [.anchored, .caseInsensitive]) != nil)
    }

    private var logicalPathForRoot: String { logicalPath(for: rootPath) }

    private func logicalPath(for path: String) -> String {
        let dataPrefix = volumePrefix + "Data/"
        guard path.hasPrefix(dataPrefix) else { return path }
        let relative = path.dropFirst(dataPrefix.count)
        var candidate = relative
        while !candidate.isEmpty {
            if let source = firmlinks[String(candidate)] {
                return source + relative.dropFirst(candidate.count)
            }
            guard let slash = candidate.lastIndex(of: "/") else { break }
            candidate = candidate[..<slash]
        }
        return path
    }

    private static func contains(_ path: String, in root: String) -> Bool {
        root == "/" || path == root || path.hasPrefix(root + "/")
    }

    static func parseFirmlinks(_ contents: String) -> [String: String] {
        var links: [String: String] = [:]
        for line in contents.split(whereSeparator: \.isNewline) {
            let fields = line.split(separator: "\t")
            guard fields.count == 2, fields[0].hasPrefix("/") else { continue }
            let target = fields[1].drop(while: { $0 == "/" })
            guard !target.isEmpty else { continue }
            links[String(target)] = String(fields[0])
        }
        return links
    }
}
