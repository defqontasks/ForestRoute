import Foundation

enum SizeFormatter {
    enum UnitSystem {
        case decimal
        case binary
    }

    static func string(
        for bytes: Int64,
        units: UnitSystem = .decimal,
        locale: Locale = .current
    ) -> String {
        let base: Double
        let symbols: [String]
        switch units {
        case .decimal:
            base = 1_000
            symbols = ["B", "KB", "MB", "GB", "TB", "PB", "EB"]
        case .binary:
            base = 1_024
            symbols = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"]
        }

        var value = Double(bytes)
        var unit = 0
        while unit < symbols.count - 1 && abs(value) >= base {
            value /= base
            unit += 1
        }

        // Promote values whose displayed precision would round up to the next unit.
        if unit > 0 && unit < symbols.count - 1 && abs(value) >= base - 0.005 {
            value /= base
            unit += 1
        }

        let number = value.formatted(
            .number.locale(locale).grouping(.never).precision(.fractionLength(0...2))
        )
        return "\(number) \(symbols[unit])"
    }
}
