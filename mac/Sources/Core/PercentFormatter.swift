import Foundation

enum PercentFormatter {
    static func fraction(for bytes: Int64, of parentBytes: Int64) -> Double {
        guard bytes > 0, parentBytes > 0 else { return 0 }
        return min(Double(bytes) / Double(parentBytes), 1)
    }

    static func string(for bytes: Int64, of parentBytes: Int64, locale: Locale = .current) -> String {
        fraction(for: bytes, of: parentBytes).formatted(
            .percent.locale(locale).precision(.fractionLength(0...2))
        )
    }
}
