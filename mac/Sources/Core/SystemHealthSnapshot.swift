import Foundation

struct SystemProcess: Identifiable, Equatable, Sendable {
    let id: Int32
    let name: String
    let cpuPercent: Double
    let memoryBytes: Int64
    let user: String
}

struct HealthDrive: Identifiable, Equatable, Sendable {
    let id: String
    let name: String
    let path: String
    let totalBytes: Int64
    let availableBytes: Int64

    var usedBytes: Int64 { max(0, totalBytes - availableBytes) }
    var usedFraction: Double { totalBytes > 0 ? Double(usedBytes) / Double(totalBytes) : 0 }
}

struct SystemHealthSnapshot: Equatable, Sendable {
    let cpuPercent: Double
    let memoryUsedBytes: Int64
    let memoryTotalBytes: Int64
    let diskReadBytesPerSecond: Double?
    let diskWriteBytesPerSecond: Double?
    let networkReceiveBytesPerSecond: Double?
    let networkSendBytesPerSecond: Double?
    let processes: [SystemProcess]
    let drives: [HealthDrive]

    static let empty = SystemHealthSnapshot(cpuPercent: 0, memoryUsedBytes: 0, memoryTotalBytes: 0,
                                            diskReadBytesPerSecond: nil, diskWriteBytesPerSecond: nil,
                                            networkReceiveBytesPerSecond: nil, networkSendBytesPerSecond: nil,
                                            processes: [], drives: [])
}

enum SystemProcessSort: String, CaseIterable, Identifiable {
    case name, pid, cpu, memory, user
    var id: Self { self }
}

enum SystemHealthFiltering {
    static func processes(_ processes: [SystemProcess], matching query: String, sort: SystemProcessSort) -> [SystemProcess] {
        let needle = query.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        return processes.filter { process in
            needle.isEmpty || process.name.lowercased().contains(needle) || process.user.lowercased().contains(needle) || String(process.id).contains(needle)
        }.sorted { lhs, rhs in
            switch sort {
            case .name: return lhs.name.localizedCaseInsensitiveCompare(rhs.name) == .orderedAscending
            case .pid: return lhs.id > rhs.id
            case .cpu: return lhs.cpuPercent > rhs.cpuPercent
            case .memory: return lhs.memoryBytes > rhs.memoryBytes
            case .user: return lhs.user.localizedCaseInsensitiveCompare(rhs.user) == .orderedAscending
            }
        }
    }
}

struct HealthHistory: Equatable, Sendable {
    private(set) var values: [Double] = []
    let limit: Int

    init(limit: Int = 60) { self.limit = max(1, limit) }

    mutating func append(_ value: Double) {
        values.append(value)
        if values.count > limit { values.removeFirst(values.count - limit) }
    }
}
