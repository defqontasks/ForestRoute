import Foundation

struct OldFileCriteria: Sendable {
    static let defaultMinimumMB = 100
    static let defaultMonths = 12

    let minimumBytes: Int64
    let cutoff: Date

    init?(minimumMB: Int, months: Int, now: Date, calendar: Calendar) {
        let (bytes, overflow) = Int64(minimumMB).multipliedReportingOverflow(by: 1_000_000)
        guard minimumMB > 0, !overflow, months > 0,
              let cutoff = calendar.date(byAdding: .month, value: -months, to: now),
              cutoff < now else { return nil }
        minimumBytes = bytes
        self.cutoff = cutoff
    }

    func includes(size: Int64, lastUse: FileLastUse) -> Bool {
        size >= minimumBytes && lastUse.date < cutoff
    }
}
