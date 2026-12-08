import Foundation

enum QuickCleanupKind: String, CaseIterable, Identifiable, Sendable {
    case caches = "User Caches"
    case derivedData = "Xcode DerivedData"
    case archives = "Xcode Archives"
    case deviceSupport = "iOS DeviceSupport"
    case backups = "iOS and iPadOS Backups"
    case downloads = "Downloads"

    var id: Self { self }

    var path: String {
        switch self {
        case .caches: "Library/Caches"
        case .derivedData: "Library/Developer/Xcode/DerivedData"
        case .archives: "Library/Developer/Xcode/Archives"
        case .deviceSupport: "Library/Developer/Xcode/iOS DeviceSupport"
        case .backups: "Library/Application Support/MobileSync/Backup"
        case .downloads: "Downloads"
        }
    }

    func risk(at url: URL, isDirectory: Bool, classify: (URL, Bool) -> DeleteRisk) -> DeleteRisk {
        let base = classify(url, isDirectory)
        let reason: String? = switch self {
        case .caches, .derivedData: nil
        case .archives: "This archive may be needed to redistribute or symbolicate a build."
        case .deviceSupport: "Xcode may need these files to debug a device."
        case .backups: "This backup may be needed to restore a device."
        case .downloads: "This item may contain personal files you want to keep."
        }
        guard base.level != .danger, let reason else { return base }
        return DeleteRisk(level: .caution, reason: reason)
    }
}

struct QuickCleanupCandidate: Identifiable, Sendable {
    let url: URL
    let kind: QuickCleanupKind
    let name: String
    let date: Date?
    let bytes: Int64
    let sizeIsIncomplete: Bool
    let risk: DeleteRisk
    let version: CleanupItemVersion

    var id: URL { url }
}
