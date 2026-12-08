import Foundation

struct DuplicateFile: Identifiable, Sendable {
    let url: URL
    let nodePath: [UUID]
    let version: RegularFileVersion

    var id: URL { url }
}

struct DuplicateGroup: Identifiable, Sendable {
    let id = UUID()
    private(set) var files: [DuplicateFile]
    private(set) var keeper: DuplicateFile
    private(set) var selected: Set<URL> = []

    init?(files: [DuplicateFile]) {
        guard files.count > 1 else { return nil }
        let ordered = files.sorted { lhs, rhs in
            let left = lhs.url.path
            let right = rhs.url.path
            return left.count == right.count ? left < right : left.count < right.count
        }
        self.files = ordered
        keeper = ordered[0]
    }

    var wastedBytes: Int64 {
        let (bytes, overflow) = keeper.version.size.multipliedReportingOverflow(by: Int64(files.count - 1))
        return overflow ? .max : bytes
    }

    var selectedExtras: [DuplicateFile] {
        files.filter { $0.id != keeper.id && selected.contains($0.id) }
    }

    mutating func keep(_ file: DuplicateFile) {
        guard files.contains(where: { $0.id == file.id }) else { return }
        keeper = file
        selected.remove(file.id)
    }

    mutating func select(_ file: DuplicateFile, _ isSelected: Bool) {
        guard file.id != keeper.id, files.contains(where: { $0.id == file.id }) else { return }
        if isSelected { selected.insert(file.id) } else { selected.remove(file.id) }
    }

    mutating func removeTrashed(_ urls: Set<URL>) {
        files.removeAll { $0.id != keeper.id && urls.contains($0.id) }
        selected.subtract(urls)
    }

    static func wastesMore(_ lhs: Self, _ rhs: Self) -> Bool {
        if lhs.wastedBytes != rhs.wastedBytes { return lhs.wastedBytes > rhs.wastedBytes }
        return lhs.keeper.url.path < rhs.keeper.url.path
    }
}
