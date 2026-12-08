import Foundation

struct InstalledApp: Sendable {
    let bundleID: String?
    let name: String
    let path: URL
    var alternateNames: [String] = []
}

struct LeftoverCandidate: Sendable, Identifiable {
    enum LocationKind: String, Sendable {
        case applicationSupport = "Application Support"
        case caches = "Caches"
        case preferences = "Preferences"
        case containers = "Containers"
        case groupContainers = "Group Containers"
        case savedState = "Saved Application State"
        case logs = "Logs"
        case httpStorages = "HTTPStorages"
        case webkit = "WebKit"
        case launchAgents = "LaunchAgents"
        case launchDaemons = "LaunchDaemons"
    }

    enum Domain: String, Sendable {
        case user = "User"
        case system = "System"
    }

    let url: URL
    let name: String
    let kind: LocationKind
    let domain: Domain
    var isDirectory = false
    var id: URL { url }
}

struct LeftoverGroup: Sendable, Identifiable {
    enum Confidence: String, Sendable {
        case high = "High"
        case medium = "Medium"
        case low = "Low"
    }

    let id: String
    let displayName: String
    let guessedBundleID: String?
    let vendor: String?
    let confidence: Confidence
    let reasons: [String]
    let members: [LeftoverCandidate]
}
