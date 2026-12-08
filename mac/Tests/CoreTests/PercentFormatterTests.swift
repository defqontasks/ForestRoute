import Foundation
import Testing
@testable import ForestRoute

@Test(arguments: [
    (Int64(1), Int64(4), 0.25),
    (0, 10, 0),
    (0, 0, 0),
    (10, 0, 0),
    (-1, 10, 0),
    (1, -10, 0),
    (10, 10, 1),
    (20, 10, 1),
])
func calculatesShareOfParent(bytes: Int64, parentBytes: Int64, expected: Double) {
    #expect(PercentFormatter.fraction(for: bytes, of: parentBytes) == expected)
}

@Test func formatsShareOfParent() {
    let locale = Locale(identifier: "en_US_POSIX")
    #expect(PercentFormatter.string(for: 1, of: 3, locale: locale) == "33.33%")
    #expect(PercentFormatter.string(for: 10, of: 0, locale: locale) == "0%")
    #expect(PercentFormatter.string(for: 20, of: 10, locale: locale) == "100%")
}
