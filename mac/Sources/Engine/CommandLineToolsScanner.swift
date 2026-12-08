import Foundation

struct CommandLineToolsScanner {
    let home: URL
    let systemRoot: URL

    func names() throws -> Set<String> {
        let brewPrefixes = ["opt/homebrew", "usr/local"].map { systemRoot.appending(path: $0) }
        let bins = brewPrefixes.map { $0.appending(path: "bin") }
            + [".local/bin", "bin", ".cargo/bin", ".npm-global/bin"].map { home.appending(path: $0) }
        var names: Set<String> = []
        for bin in bins {
            for item in children(of: bin) {
                try Task.checkCancellation()
                let target = item.resolvingSymlinksInPath()
                if (try? target.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile) == true,
                   FileManager.default.isExecutableFile(atPath: target.path) {
                    names.insert(item.lastPathComponent)
                }
            }
        }
        for prefix in brewPrefixes {
            for location in ["Cellar", "Caskroom"] {
                for item in children(of: prefix.appending(path: location)) {
                    try Task.checkCancellation()
                    if (try? item.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true {
                        names.insert(item.lastPathComponent)
                    }
                }
            }
        }
        return names
    }

    private func children(of folder: URL) -> [URL] {
        (try? FileManager.default.contentsOfDirectory(
            at: folder, includingPropertiesForKeys: [], options: .skipsHiddenFiles
        )) ?? []
    }
}
