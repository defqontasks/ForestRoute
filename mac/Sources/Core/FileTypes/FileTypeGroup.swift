enum FileTypeGroup: Hashable, Sendable {
    case category(FileTypeCategory)
    case fileExtension(String)

    var label: String {
        switch self {
        case .category(let category): category.rawValue
        case .fileExtension(let ext): ext.isEmpty ? "No extension" : ".\(ext)"
        }
    }
}

struct FileTypeRow: Identifiable, Sendable {
    let id: FileTypeGroup
    let category: FileTypeCategory
    let allocatedSize: Int64
    let fileCount: Int
    let fraction: Double

    var name: String { id.label }
    var categoryName: String { category.rawValue }
}
