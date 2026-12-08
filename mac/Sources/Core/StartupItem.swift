import Foundation

enum StartupItemLocation: String, CaseIterable, Sendable {
    case loginItem = "Login Item"
    case userAgent = "User LaunchAgent"
    case systemAgent = "System LaunchAgent"
    case userDaemon = "User LaunchDaemon"
    case systemDaemon = "System LaunchDaemon"

    var requiresAdministrator: Bool {
        self == .systemAgent || self == .systemDaemon
    }
}

struct StartupItem: Identifiable, Sendable {
    let url: URL
    let label: String
    let location: StartupItemLocation
    let isLoaded: Bool?

    var id: URL { url }
}

enum StartupItemSort: String, CaseIterable, Identifiable, Sendable {
    case label, location, state
    var id: Self { self }
}

enum StartupItemOrdering {
    static func sorted(_ items: [StartupItem], by sort: StartupItemSort) -> [StartupItem] {
        items.sorted { lhs, rhs in
            let comparison: ComparisonResult
            switch sort {
            case .label: comparison = lhs.label.localizedStandardCompare(rhs.label)
            case .location: comparison = lhs.location.rawValue.localizedStandardCompare(rhs.location.rawValue)
            case .state:
                let left = stateRank(lhs.isLoaded)
                let right = stateRank(rhs.isLoaded)
                comparison = left == right ? .orderedSame : (left < right ? .orderedAscending : .orderedDescending)
            }
            return comparison == .orderedAscending || (comparison == .orderedSame && lhs.url.path < rhs.url.path)
        }
    }

    private static func stateRank(_ state: Bool?) -> Int {
        switch state { case true: 0; case false: 1; case nil: 2 }
    }
}

enum StartupApplicationSort: String, CaseIterable, Identifiable, Sendable {
    case name, size, lastUsed, path

    var id: Self { self }
    var title: String {
        switch self {
        case .name: "Name"
        case .size: "Size"
        case .lastUsed: "Last Used"
        case .path: "Path"
        }
    }
}

enum StartupApplicationOrdering {
    static func sorted(_ applications: [StartupApplication], by sort: StartupApplicationSort) -> [StartupApplication] {
        applications.sorted { lhs, rhs in
            switch sort {
            case .name:
                return tieBreak(lhs, rhs, primary: lhs.name.localizedStandardCompare(rhs.name))
            case .size:
                return tieBreak(lhs, rhs, primary: lhs.size == rhs.size ? .orderedSame : (lhs.size > rhs.size ? .orderedAscending : .orderedDescending))
            case .lastUsed:
                let left = lhs.lastUsed ?? .distantPast
                let right = rhs.lastUsed ?? .distantPast
                return tieBreak(lhs, rhs, primary: left == right ? .orderedSame : (left > right ? .orderedAscending : .orderedDescending))
            case .path:
                return lhs.url.path.localizedStandardCompare(rhs.url.path) == .orderedAscending
            }
        }
    }

    private static func tieBreak(_ lhs: StartupApplication, _ rhs: StartupApplication, primary: ComparisonResult) -> Bool {
        primary == .orderedAscending || (primary == .orderedSame && lhs.url.path < rhs.url.path)
    }
}
