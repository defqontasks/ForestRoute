import Foundation

/// Reads the public IORegistry and `pmset` reports; neither command requires root access.
enum BatteryReader {
    private static let batteryPresent = snapshot().hasBattery

    static func hasBattery() -> Bool { batteryPresent }

    static func snapshot() -> BatterySnapshot {
        BatteryParser.parse(ioreg: command("/usr/sbin/ioreg", ["-r", "-c", "AppleSmartBattery"]),
                            pmset: command("/usr/bin/pmset", ["-g", "batt"]))
    }

    private static func command(_ executable: String, _ arguments: [String]) -> String {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: executable)
        process.arguments = arguments
        let output = Pipe()
        process.standardOutput = output
        process.standardError = Pipe()
        do { try process.run(); process.waitUntilExit() } catch { return "" }
        return String(data: output.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8) ?? ""
    }
}

enum BatteryParser {
    static func parse(ioreg: String, pmset: String) -> BatterySnapshot {
        guard ioreg.contains("AppleSmartBattery") || value("BatteryInstalled", in: ioreg) == 1 else { return .unavailable }
        let design = value("DesignCapacity", in: ioreg)
        let full = value("MaxCapacity", in: ioreg) ?? value("AppleRawMaxCapacity", in: ioreg)
        let current = value("CurrentCapacity", in: ioreg) ?? value("AppleRawCurrentCapacity", in: ioreg)
        let charge = current.flatMap { current in full.map { max(0, min(100, Int((Double(current) / Double($0) * 100).rounded()))) } } ?? percent(in: pmset)
        let charging = bool("IsCharging", in: ioreg)
        let charged = bool("FullyCharged", in: ioreg)
        let state = charged == true ? "Fully charged" : charging == true ? "Charging" : pmset.lowercased().contains("discharging") ? "Discharging" : "Not charging"
        let attached = bool("ExternalConnected", in: ioreg) ?? (pmset.contains("AC Power") ? true : nil)
        let health = full.flatMap { full in design.map { max(0, min(100, Int((Double(full) / Double($0) * 100).rounded()))) } }
        return BatterySnapshot(hasBattery: true, healthPercent: health, cycleCount: value("CycleCount", in: ioreg),
                               designCapacity: design, fullChargeCapacity: full, chargePercent: charge, state: state,
                               adapterAttached: attached, adapterWatts: value("Watts", in: ioreg))
    }

    private static func value(_ key: String, in text: String) -> Int? {
        let pattern = "\\\"?\(NSRegularExpression.escapedPattern(for: key))\\\"?\\s*=\\s*(?:\\\"?)([0-9]+)"
        guard let match = try? NSRegularExpression(pattern: pattern).firstMatch(in: text, range: NSRange(text.startIndex..., in: text)), let range = Range(match.range(at: 1), in: text) else { return nil }
        return Int(text[range])
    }

    private static func bool(_ key: String, in text: String) -> Bool? {
        guard let match = try? NSRegularExpression(pattern: "\\\"?\(NSRegularExpression.escapedPattern(for: key))\\\"?\\s*=\\s*(Yes|No|true|false|1|0)", options: [.caseInsensitive]).firstMatch(in: text, range: NSRange(text.startIndex..., in: text)), let range = Range(match.range(at: 1), in: text) else { return nil }
        return ["yes", "true", "1"].contains(text[range].lowercased())
    }

    private static func percent(in text: String) -> Int? {
        guard let match = try? NSRegularExpression(pattern: "([0-9]{1,3})%", options: []).firstMatch(in: text, range: NSRange(text.startIndex..., in: text)), let range = Range(match.range(at: 1), in: text) else { return nil }
        return Int(text[range])
    }
}
