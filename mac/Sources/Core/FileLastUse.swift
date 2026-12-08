import Foundation

struct FileLastUse: Equatable, Sendable {
    enum Source: String, Sendable {
        case spotlight = "Spotlight"
        case access = "Access Date"
        case modification = "Modified Date"
    }

    let date: Date
    let source: Source

    static func resolve(spotlight: Date?, fallback: () -> (access: Date?, modification: Date?)) -> Self? {
        if let spotlight { return Self(date: spotlight, source: .spotlight) }
        let (access, modification) = fallback()
        if let access { return Self(date: access, source: .access) }
        if let modification { return Self(date: modification, source: .modification) }
        return nil
    }
}
