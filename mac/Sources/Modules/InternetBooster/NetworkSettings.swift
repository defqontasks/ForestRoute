import Foundation

struct NetworkService: Identifiable, Equatable, Sendable {
    let id: String
    let device: String?
    let order: Int
}

struct DNSSettings: Codable, Equatable, Sendable {
    var servers: [String]

    var displayValue: String { servers.isEmpty ? "Automatic (from your network)" : servers.joined(separator: ", ") }
}

struct ProxyEndpoint: Codable, Equatable, Sendable {
    var enabled: Bool
    var host: String
    var port: Int
}

struct ProxySettings: Codable, Equatable, Sendable {
    var web: ProxyEndpoint
    var secureWeb: ProxyEndpoint
    var automaticURL: String?
    var bypassDomains: [String]
}

struct NetworkServiceSettings: Codable, Equatable, Sendable {
    var service: String
    var dns: DNSSettings
    var proxy: ProxySettings
    var mtu: Int?
}

struct NetworkSettingsSnapshot: Codable, Equatable, Sendable {
    var services: [NetworkServiceSettings]
    var serviceOrder: [String]
}

enum NetworkSettingsParser {
    static func dnsServers(_ output: String) -> DNSSettings {
        let trimmed = output.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.localizedCaseInsensitiveContains("There aren't any") else { return DNSSettings(servers: []) }
        return DNSSettings(servers: trimmed.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty })
    }

    static func proxyEndpoint(_ output: String) -> ProxyEndpoint {
        let values = keyValues(output)
        return ProxyEndpoint(enabled: values["Enabled"] == "Yes", host: values["Server"] ?? "", port: Int(values["Port"] ?? "") ?? 0)
    }

    static func serviceOrder(_ output: String) -> [NetworkService] {
        output.split(whereSeparator: \.isNewline).enumerated().compactMap { index, line in
            let text = String(line)
            guard let close = text.firstIndex(of: ")") else { return nil }
            let remainder = text[text.index(after: close)...].trimmingCharacters(in: .whitespaces)
            guard !remainder.isEmpty, !remainder.hasPrefix("*") else { return nil }
            let parts = remainder.split(separator: ",", maxSplits: 1).map { $0.trimmingCharacters(in: .whitespaces) }
            return NetworkService(id: parts[0], device: parts.count > 1 ? parts[1].replacingOccurrences(of: "Device: ", with: "") : nil, order: index)
        }
    }

    static func normalizedServers(_ text: String) -> [String] {
        text.split { $0 == "," || $0.isWhitespace || $0.isNewline }.map(String.init)
    }

    private static func keyValues(_ output: String) -> [String: String] {
        Dictionary(uniqueKeysWithValues: output.split(whereSeparator: \.isNewline).compactMap { line in
            let parts = line.split(separator: ":", maxSplits: 1).map { $0.trimmingCharacters(in: .whitespaces) }
            return parts.count == 2 ? (parts[0], parts[1]) : nil
        })
    }
}

enum NetworkSettingsReverter {
    static func commands(for snapshot: NetworkSettingsSnapshot) -> [[String]] {
        snapshot.services.flatMap { settings in
            let dns = ["-setdnsservers", settings.service] + (settings.dns.servers.isEmpty ? ["Empty"] : settings.dns.servers)
            let web = ["-setwebproxy", settings.service, settings.proxy.web.host, String(settings.proxy.web.port)]
            let webState = ["-setwebproxystate", settings.service, settings.proxy.web.enabled ? "on" : "off"]
            let secure = ["-setsecurewebproxy", settings.service, settings.proxy.secureWeb.host, String(settings.proxy.secureWeb.port)]
            let secureState = ["-setsecurewebproxystate", settings.service, settings.proxy.secureWeb.enabled ? "on" : "off"]
            var result = [dns, web, webState, secure, secureState]
            if let mtu = settings.mtu { result.append(["-setMTU", settings.service, String(mtu)]) }
            return result
        } + (snapshot.serviceOrder.isEmpty ? [] : [["-ordernetworkservices"] + snapshot.serviceOrder])
    }
}
