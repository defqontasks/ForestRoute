import Darwin
import Foundation

/// Headless benchmark modes scan, print timing and totals, then exit.
enum ScanBenchmark {
    static func runIfRequested(arguments: [String] = CommandLine.arguments) {
        let modes = ["--bench", "--bench-cached", "--bench-cache-full"]
        guard let flag = arguments.dropFirst().firstIndex(where: { modes.contains($0) }) else { return }
        guard flag + 1 < arguments.endIndex, !arguments[flag + 1].isEmpty else {
            print("Usage: ForestRoute [--bench | --bench-cached | --bench-cache-full] <dir>")
            exit(2)
        }
        let mode = arguments[flag]
        let path = (arguments[flag + 1] as NSString).expandingTildeInPath
        let url = URL(fileURLWithPath: path, isDirectory: true)

        Task.detached {
            let start = ContinuousClock.now
            do {
                let scanner = DiskScanner(exclusions: .current())
                let summary: ScanSummary
                if mode == "--bench" {
                    summary = try await scanner.scanWithSummary(rootURL: url, onSnapshot: { _ in })
                } else {
                    let cache = ProcessInfo.processInfo.environment["FORESTROUTE_BENCH_CACHE"].map {
                        ScanCache(directory: URL(filePath: $0, directoryHint: .isDirectory).standardizedFileURL)
                    } ?? .standard
                    guard let result = try await CachedScan(cache: cache, exclusions: scanner.exclusions).scan(
                        rootURL: url, cachedOnly: mode == "--bench-cached", ignoreCache: mode == "--bench-cache-full",
                        onCached: { _ in
                            print(String(format: "BENCH cached_preview_seconds=%.3f", seconds(since: start)))
                            fflush(nil)
                        },
                        onRefresh: { mode, reason, count in
                            print("BENCH refresh_mode=\(mode) refresh_reason=\(reason) dirs_rescanned=\(count)")
                            fflush(nil)
                        },
                        onSnapshot: { _ in }
                    ) else {
                        throw CocoaError(.fileReadNoSuchFile)
                    }
                    summary = result
                }
                let elapsed = seconds(since: start)
                let root = summary.root
                let items = root.fileCount + root.folderCount
                print(String(
                    format: "BENCH path=%@ seconds=%.3f files=%ld folders=%ld items=%ld items_per_sec=%.0f allocated_bytes=%lld logical_bytes=%lld skipped=%ld workers=%ld",
                    path, elapsed, root.fileCount, root.folderCount, items,
                    Double(items) / max(elapsed, 0.001),
                    root.allocatedSize, root.logicalSize, summary.skippedCount, scanner.workerCount
                ))
                exit(0)
            } catch {
                print("BENCH failed: \(error)")
                exit(1)
            }
        }
        dispatchMain()
    }

    private static func seconds(since start: ContinuousClock.Instant) -> Double {
        let elapsed = start.duration(to: .now)
        return Double(elapsed.components.seconds) + Double(elapsed.components.attoseconds) / 1e18
    }
}
