import Foundation
import Testing
@testable import ForestRoute

private let testLocale = Locale(identifier: "en_US_POSIX")

@Test(arguments: [
    (Int64(0), "0 B"),
    (999, "999 B"),
    (1_000, "1 KB"),
    (999_999, "1 MB"),
    (512_000_000, "512 MB"),
    (1_420_000_000, "1.42 GB"),
    (2_500_000_000_000, "2.5 TB"),
])
func formatsDecimalSizes(bytes: Int64, expected: String) {
    #expect(SizeFormatter.string(for: bytes, locale: testLocale) == expected)
}

@Test(arguments: [
    (Int64(1_023), "1023 B"),
    (1_024, "1 KiB"),
    (1_536, "1.5 KiB"),
    (1_048_576, "1 MiB"),
    (1_073_741_824, "1 GiB"),
    (1_099_511_627_776, "1 TiB"),
    (Int64.min, "-8 EiB"),
])
func formatsBinarySizes(bytes: Int64, expected: String) {
    #expect(SizeFormatter.string(for: bytes, units: .binary, locale: testLocale) == expected)
}
