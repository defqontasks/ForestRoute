import Darwin
import Foundation
import Testing
@testable import ForestRoute

struct OldFilesTests {
    private let now = Date(timeIntervalSince1970: 1_740_787_200) // 2025-03-01 UTC
    private let lastYear = Date(timeIntervalSince1970: 1_709_251_200) // 2024-03-01 UTC
    private let rootURL = URL(fileURLWithPath: "/fixture", isDirectory: true)

    private var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(secondsFromGMT: 0)!
        return calendar
    }

    @Test func dateSourcePrecedence() {
        let modification = lastYear.addingTimeInterval(-1)
        #expect(FileLastUse.resolve(spotlight: lastYear) {
            Issue.record("Spotlight should skip filesystem dates")
            return (now, modification)
        } == FileLastUse(date: lastYear, source: .spotlight))
        #expect(FileLastUse.resolve(spotlight: nil) { (now, modification) }
                == FileLastUse(date: now, source: .access))
        #expect(FileLastUse.resolve(spotlight: nil) { (nil, modification) }
                == FileLastUse(date: modification, source: .modification))
        #expect(FileLastUse.resolve(spotlight: nil) { (nil, nil) } == nil)
    }

    @Test func defaultsUseCalendarMonthsAndInclusiveMinimumSize() throws {
        let criteria = try #require(OldFileCriteria(
            minimumMB: OldFileCriteria.defaultMinimumMB, months: OldFileCriteria.defaultMonths,
            now: now, calendar: calendar
        ))
        #expect(criteria.minimumBytes == 100_000_000)
        #expect(criteria.cutoff == lastYear)
        let older = FileLastUse(date: lastYear.addingTimeInterval(-1), source: .access)
        let exactlyAtCutoff = FileLastUse(date: lastYear, source: .access)
        #expect(criteria.includes(size: 100_000_000, lastUse: older))
        #expect(!criteria.includes(size: 99_999_999, lastUse: older))
        #expect(!criteria.includes(size: 100_000_000, lastUse: exactlyAtCutoff))
        #expect(OldFileCriteria(minimumMB: Int.max, months: 1, now: now, calendar: calendar) == nil)
        #expect(OldFileCriteria(minimumMB: 1, months: 0, now: now, calendar: calendar) == nil)
    }

    @Test func findsOnlyLargeOldRegularFilesInSharedTree() throws {
        let criteria = try #require(OldFileCriteria(minimumMB: 1, months: 6, now: now, calendar: calendar))
        let large = file("nested/large", bytes: 4_000_000)
        let medium = file("medium", bytes: 2_000_000)
        let small = file("small", bytes: 400)
        let recent = file("recent", bytes: 4_000_000)
        let undated = file("undated", bytes: 4_000_000)
        let changedSize = file("changed", bytes: 4_000_000)
        let nonRegular = file("non-regular", bytes: 4_000_000)
        let nested = DiskNode(url: rootURL.appending(path: "nested"), isDirectory: true, children: [large])
        let root = DiskNode(
            url: rootURL, isDirectory: true,
            children: [medium, small, recent, undated, changedSize, nonRegular, nested]
        )
        let risk = DeleteRisk(level: .caution, reason: "Fixture")
        var checkedDates: Set<URL> = []
        let matches = try OldFiles.find(in: root, criteria: criteria, versionAt: { url in
            var info = stat()
            info.st_mode = mode_t(url == nonRegular.url ? S_IFLNK : S_IFREG)
            info.st_size = url == changedSize.url ? 400 : (url == medium.url ? 2_000_000 : 4_000_000)
            return RegularFileVersion(info)
        }, lastUseAt: { url in
            checkedDates.insert(url)
            if url == undated.url { return nil }
            if url == recent.url { return FileLastUse(date: now, source: .spotlight) }
            return FileLastUse(date: lastYear, source: .modification)
        }, riskAt: { _ in risk })

        #expect(checkedDates == Set([large.url, medium.url, recent.url, undated.url]))
        #expect(matches.map(\.id) == [large.id, medium.id])
        let match = try #require(matches.first)
        #expect(match.nodePath == [root.id, nested.id, large.id])
        #expect(match.risk == risk)
        #expect(match.lastUse == FileLastUse(date: lastYear, source: .modification))
    }

    @Test func stopsBeforeReadingMetadataWhenCancelled() async throws {
        let criteria = try #require(OldFileCriteria(minimumMB: 1, months: 6, now: now, calendar: calendar))
        let root = file("large", bytes: 4_000_000)
        let job = Task {
            withUnsafeCurrentTask { $0?.cancel() }
            return try OldFiles.find(in: root, criteria: criteria, versionAt: { _ in
                Issue.record("Read file metadata after cancellation")
                return nil
            }, riskAt: { _ in DeleteRisk(level: .caution, reason: "Fixture") })
        }

        await #expect(throws: CancellationError.self) { try await job.value }
    }

    private func file(_ path: String, bytes: Int64) -> DiskNode {
        DiskNode(url: rootURL.appending(path: path), isDirectory: false, logicalSize: bytes)
    }
}
