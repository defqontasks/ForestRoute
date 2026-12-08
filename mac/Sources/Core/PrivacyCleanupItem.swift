import Foundation

enum PrivacyCleanupKind: String, CaseIterable, Identifiable, Sendable {
    case safariCache = "Safari Cache"
    case safariHistory = "Safari History"
    case chromeCache = "Chrome Cache"
    case chromeHistory = "Chrome History"
    case firefoxCache = "Firefox Cache"
    case firefoxHistory = "Firefox History"
    case edgeCache = "Edge Cache"
    case edgeHistory = "Edge History"

    var id: Self { self }
    var isHistory: Bool { rawValue.hasSuffix("History") }
    var browser: String { rawValue.split(separator: " ").first.map(String.init) ?? rawValue }
}

struct PrivacyCleanupItem: Identifiable, Sendable {
    let url: URL
    let kind: PrivacyCleanupKind
    let bytes: Int64
    let count: Int
    let incomplete: Bool
    let version: CleanupItemVersion

    var id: URL { url }
    var risk: DeleteRisk {
        kind.isHistory
            ? .init(level: .caution, reason: "This removes browsing history for this profile.")
            : .init(level: .safe, reason: "This is browser cache data that the browser can recreate.")
    }
}

struct PrivacyCleanupScan: Sendable {
    struct Issue: Hashable, Sendable {
        let path: String
        let message: String
        let permissionDenied: Bool
    }

    var items: [PrivacyCleanupItem] = []
    var issues: Set<Issue> = []
    let recentItemsMessage = "macOS global Recent Documents, Servers, and Applications lists cannot be cleared with a supported public API."
}
