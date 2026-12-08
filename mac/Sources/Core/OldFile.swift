import Foundation

struct OldFile: Identifiable, Sendable {
    let node: DiskNode
    let nodePath: [UUID]
    let url: URL
    let version: RegularFileVersion
    let lastUse: FileLastUse
    let risk: DeleteRisk

    var id: UUID { node.id }
    var size: Int64 { version.size }

    func validateForTrash(_ current: DiskNode) throws {
        guard current.url.path == url.path, RegularFileVersion.read(at: url) == version else {
            throw CocoaError(.fileWriteUnknown, userInfo: [
                NSLocalizedDescriptionKey: "This file has changed. Rescan and review it before moving it to Trash.",
            ])
        }
    }
}
