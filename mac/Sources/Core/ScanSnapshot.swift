import Foundation

struct ScanSnapshot: Codable, Identifiable, Sendable {
    let id: UUID
    let date: Date
    let exclusions: ScanExclusions
    let elapsedSeconds: Double?

    init(id: UUID = UUID(), date: Date = .now, exclusions: ScanExclusions, elapsedSeconds: Double? = nil) {
        self.id = id
        self.date = date
        self.exclusions = exclusions
        self.elapsedSeconds = elapsedSeconds
    }
}
