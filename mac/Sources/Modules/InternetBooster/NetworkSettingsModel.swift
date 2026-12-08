import AppKit
import Foundation

@MainActor
final class NetworkSettingsModel: ObservableObject {
    @Published private(set) var services: [NetworkService] = []
    @Published private(set) var settings: [String: NetworkServiceSettings] = [:]
    @Published private(set) var serviceOrder: [String] = []
    @Published var message: String?
    @Published var isLoading = false
    @Published var latencyResult: String?

    private let revertKey = "InternetBooster.revertSnapshot"

    func refresh() {
        isLoading = true
        Task.detached { [weak self] in
            let snapshot = NetworkSettingsReader.read()
            await MainActor.run {
                self?.services = snapshot.services.enumerated().map { NetworkService(id: $0.element.service, device: nil, order: $0.offset) }
                self?.settings = Dictionary(uniqueKeysWithValues: snapshot.services.map { ($0.service, $0) })
                self?.serviceOrder = snapshot.serviceOrder
                self?.isLoading = false
            }
        }
    }

    func saveDNS(service: String, serversText: String) { apply([["-setdnsservers", service] + (NetworkSettingsParser.normalizedServers(serversText).isEmpty ? ["Empty"] : NetworkSettingsParser.normalizedServers(serversText))]) }

    func saveProxy(service: String, web: ProxyEndpoint, secure: ProxyEndpoint) {
        apply([
            ["-setwebproxy", service, web.host, String(web.port)], ["-setwebproxystate", service, web.enabled ? "on" : "off"],
            ["-setsecurewebproxy", service, secure.host, String(secure.port)], ["-setsecurewebproxystate", service, secure.enabled ? "on" : "off"],
        ])
    }

    func saveMTU(service: String, mtu: Int) { apply([["-setMTU", service, String(mtu)]]) }
    func saveServiceOrder(_ order: [String]) { apply([["-ordernetworkservices"] + order]) }
    func flushDNS() { apply([["-flushcache"], ["-HUP", "mDNSResponder"]], executables: ["/usr/bin/dscacheutil", "/usr/bin/killall"], savesRevert: false) }

    func revert() {
        guard let data = UserDefaults.standard.data(forKey: revertKey), let snapshot = try? JSONDecoder().decode(NetworkSettingsSnapshot.self, from: data) else {
            message = "There is no saved network change to revert."; return
        }
        apply(NetworkSettingsReverter.commands(for: snapshot), savesRevert: false)
    }

    func testLatency(host: String) {
        let trimmed = host.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, !trimmed.contains(where: { $0.isWhitespace || $0 == "/" }) else { message = "Enter a host name or IP address before starting a test."; return }
        latencyResult = "Testing \(trimmed)…"
        Task.detached { [weak self] in
            let result = ProcessRunner.run("/sbin/ping", arguments: ["-c", "3", "-W", "1000", trimmed])
            await MainActor.run { self?.latencyResult = result.status == 0 ? result.output.trimmingCharacters(in: .whitespacesAndNewlines) : "The test could not reach \(trimmed)." }
        }
    }

    private func apply(_ commands: [[String]], executables: [String]? = nil, savesRevert: Bool = true) {
        if savesRevert { saveSnapshot() }
        Task.detached { [weak self] in
            let paths = executables ?? Array(repeating: "/usr/sbin/networksetup", count: commands.count)
            let standard = zip(paths, commands).map { ProcessRunner.run($0.0, arguments: $0.1) }
            let results = standard.contains(where: { $0.status != 0 }) ? NetworkSettingsAdministrator.run(paths: paths, commands: commands) : standard
            await MainActor.run {
                if results.allSatisfy({ $0.status == 0 }) { self?.refresh() }
                else { self?.message = "macOS did not apply the change. \(results.map(\.output).joined(separator: " ").trimmingCharacters(in: .whitespacesAndNewlines))" }
            }
        }
    }

    private func saveSnapshot() {
        let snapshot = NetworkSettingsSnapshot(services: Array(settings.values), serviceOrder: serviceOrder)
        if let data = try? JSONEncoder().encode(snapshot) { UserDefaults.standard.set(data, forKey: revertKey) }
    }
}

private enum NetworkSettingsReader {
    static func read() -> NetworkSettingsSnapshot {
        let names = ProcessRunner.run("/usr/sbin/networksetup", arguments: ["-listallnetworkservices"]).output.split(whereSeparator: \.isNewline).map(String.init).filter { !$0.hasPrefix("An asterisk") && !$0.isEmpty }
        let items = names.map { service in
            let dns = NetworkSettingsParser.dnsServers(ProcessRunner.run("/usr/sbin/networksetup", arguments: ["-getdnsservers", service]).output)
            let web = NetworkSettingsParser.proxyEndpoint(ProcessRunner.run("/usr/sbin/networksetup", arguments: ["-getwebproxy", service]).output)
            let secure = NetworkSettingsParser.proxyEndpoint(ProcessRunner.run("/usr/sbin/networksetup", arguments: ["-getsecurewebproxy", service]).output)
            let auto = ProcessRunner.run("/usr/sbin/networksetup", arguments: ["-getautoproxyurl", service]).output
            let bypass = ProcessRunner.run("/usr/sbin/networksetup", arguments: ["-getproxybypassdomains", service]).output.split(whereSeparator: \.isNewline).map { String($0).trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty && $0 != "There aren't any bypass domains set on \(service)." }
            let mtu = Int(ProcessRunner.run("/usr/sbin/networksetup", arguments: ["-getMTU", service]).output.components(separatedBy: CharacterSet.decimalDigits.inverted).first(where: { !$0.isEmpty }) ?? "")
            return NetworkServiceSettings(service: service, dns: dns, proxy: ProxySettings(web: web, secureWeb: secure, automaticURL: auto.contains("URL:") ? auto : nil, bypassDomains: bypass), mtu: mtu)
        }
        let order = NetworkSettingsParser.serviceOrder(ProcessRunner.run("/usr/sbin/networksetup", arguments: ["-listnetworkserviceorder"]).output).map(\.id)
        return NetworkSettingsSnapshot(services: items, serviceOrder: order.isEmpty ? names : order)
    }
}

private enum NetworkSettingsAdministrator {
    static func run(paths: [String], commands: [[String]]) -> [ProcessResult] {
        let command = zip(paths, commands).map { path, arguments in ([path] + arguments).map(shellQuote).joined(separator: " ") }.joined(separator: "; ")
        var error: NSDictionary?
        let source = "do shell script \"\(appleScriptString(command))\" with administrator privileges"
        let result = NSAppleScript(source: source)?.executeAndReturnError(&error)
        return error == nil && result != nil ? commands.map { _ in ProcessResult(status: 0, output: "") } : [ProcessResult(status: -1, output: error?[NSAppleScript.errorMessage] as? String ?? "Administrator authorization was denied.")]
    }

    private static func shellQuote(_ value: String) -> String { "'\(value.replacingOccurrences(of: "'", with: "'\\\"'\\\"'"))'" }
    private static func appleScriptString(_ value: String) -> String {
        value.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"")
    }
}
