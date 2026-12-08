import Foundation

enum SunburstLayout {
    static let circle = 0...(2 * Double.pi)

    /// Divides a parent's angles in input order. Zero weights have no sweep.
    static func angles(weights: [Double], in parent: ClosedRange<Double> = circle) -> [ClosedRange<Double>] {
        let total = weights.reduce(0, +)
        guard total > 0 else { return [] }
        let sweep = parent.upperBound - parent.lowerBound
        var sum = 0.0
        var start = parent.lowerBound
        return weights.map { weight in
            sum += weight
            let end = min(parent.upperBound, max(start, parent.lowerBound + sweep * (sum / total)))
            defer { start = end }
            return start...end
        }
    }
}
