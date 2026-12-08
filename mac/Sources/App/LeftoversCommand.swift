import Darwin
import Foundation

enum LeftoversCommand {
    static func runIfRequested(arguments: [String] = CommandLine.arguments) {
        guard arguments.dropFirst().contains("--leftovers") else { return }

        Task.detached {
            do {
                let result = try await LeftoverScanner().scan()
                print("\(result.groups.count) probable leftover groups (allocated size)")
                for group in result.groups.prefix(15) {
                    let guess = group.group.guessedBundleID.map { " (\($0))" } ?? ""
                    print("\(group.group.displayName)\(guess) | \(group.group.confidence.rawValue) | \(ByteFormatting.string(for: group.bytes)) | \(group.members.count) paths")
                    for item in group.members.prefix(2) {
                        print("  \(item.candidate.url.path)")
                    }
                }
                print("Skipped locations (\(result.skippedLocations.count))")
                for location in result.skippedLocations {
                    print("  \(location.url.path) — \(location.reason)")
                }
                exit(0)
            } catch {
                print("Leftovers scan failed: \(error.localizedDescription)")
                exit(1)
            }
        }
        dispatchMain()
    }
}
