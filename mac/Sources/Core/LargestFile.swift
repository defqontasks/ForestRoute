import Foundation

struct LargestFile: Identifiable, Sendable {
    let node: DiskNode
    let nodePath: [UUID]
    let url: URL
    let risk: DeleteRisk

    var id: UUID { node.id }
    var name: String { node.name }
    var allocatedSize: Int64 { node.allocatedSize }
    var modifiedDate: Date? { node.modifiedDate }
    var path: String { url.path }
    var riskLevel: DeleteRiskLevel { risk.level }
    var fileExtension: String { url.pathExtension.lowercased() }
}
