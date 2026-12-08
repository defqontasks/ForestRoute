import Foundation

struct LaunchPlistScanner: Sendable {
    let home: URL

    func scan() -> [StartupItem] {
        let locations: [(URL, StartupItemLocation)] = [
            (home.appending(path: "Library/LaunchAgents"), .userAgent),
            (URL(fileURLWithPath: "/Library/LaunchAgents"), .systemAgent),
            (home.appending(path: "Library/LaunchDaemons"), .userDaemon),
            (URL(fileURLWithPath: "/Library/LaunchDaemons"), .systemDaemon),
        ]
        let loaded = loadedLabels()
        return locations.flatMap { folder, location in
            (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil))?.compactMap { url in
                guard url.pathExtension == "plist", let label = Self.label(in: url) else { return nil }
                let isLoaded = location.requiresAdministrator ? nil : loaded.contains(label)
                return StartupItem(url: url, label: label, location: location, isLoaded: isLoaded)
            } ?? []
        }
    }

    static func label(in url: URL) -> String? {
        guard let data = try? Data(contentsOf: url),
              let plist = try? PropertyListSerialization.propertyList(from: data, format: nil) as? [String: Any],
              let label = plist["Label"] as? String, !label.isEmpty else { return nil }
        return label
    }

    private func loadedLabels() -> Set<String> {
        let uid = getuid()
        let result = ProcessRunner.run("/bin/launchctl", arguments: ["print", "user/\(uid)"])
        guard result.status == 0 else { return [] }
        return Set(result.output.split(separator: "\n").compactMap { line in
            let value = line.trimmingCharacters(in: .whitespaces)
            guard value.hasPrefix("\""), let end = value.dropFirst().firstIndex(of: "\"") else { return nil }
            return String(value[value.index(after: value.startIndex)..<end])
        })
    }
}

struct ProcessResult: Sendable { let status: Int32; let output: String }
enum ProcessRunner {
    static func run(_ executable: String, arguments: [String]) -> ProcessResult {
        let process = Process()
        let output = Pipe()
        process.executableURL = URL(fileURLWithPath: executable)
        process.arguments = arguments
        process.standardOutput = output
        process.standardError = output
        do { try process.run(); process.waitUntilExit() } catch { return ProcessResult(status: -1, output: error.localizedDescription) }
        return ProcessResult(status: process.terminationStatus, output: String(data: output.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8) ?? "")
    }
}
