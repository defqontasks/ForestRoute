import Darwin
import Foundation

enum LocalDeleteRisk {
    static let context = DeleteRiskContext(
        homeDirectoryURL: FileManager.default.homeDirectoryForCurrentUser.resolvingSymlinksInPath(),
        runningAppBundlePath: Bundle.main.bundleURL.pathExtension.lowercased() == "app"
            ? Bundle.main.bundleURL.resolvingSymlinksInPath().path : nil
    )

    static func current(for node: DiskNode) -> DeleteRisk {
        current(for: node.url, isDirectory: node.isDirectory)
    }

    static func current(for url: URL, isDirectory: Bool) -> DeleteRisk {
        let liveContext = DeleteRiskContext(
            homeDirectoryURL: context.homeDirectoryURL,
            runningAppBundlePath: context.runningAppBundlePath,
            isSIPProtected: { url in
                var info = stat()
                return lstat(url.path, &info) == 0 && info.st_flags & UInt32(SF_RESTRICTED) != 0
            }
        )
        let resolved = url.resolvingSymlinksInPath()
        let originalRisk = DeleteRisk.classify(url: url, isDirectory: isDirectory, context: liveContext)
        var info = stat()
        let resolvedIsDirectory = stat(resolved.path, &info) == 0
            ? info.st_mode & S_IFMT == S_IFDIR : isDirectory
        let resolvedRisk = DeleteRisk.classify(url: resolved, isDirectory: resolvedIsDirectory, context: liveContext)
        return resolvedRisk.level > originalRisk.level ? resolvedRisk : originalRisk
    }
}
