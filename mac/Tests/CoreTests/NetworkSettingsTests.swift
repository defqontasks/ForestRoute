import Testing
@testable import ForestRoute

@Test func parsesDNSAndProxySettings() {
    #expect(NetworkSettingsParser.dnsServers("1.1.1.1\n8.8.8.8\n").servers == ["1.1.1.1", "8.8.8.8"])
    #expect(NetworkSettingsParser.dnsServers("There aren't any DNS Servers set on Wi-Fi.").servers.isEmpty)
    #expect(NetworkSettingsParser.proxyEndpoint("Enabled: Yes\nServer: proxy.local\nPort: 8080\n") == ProxyEndpoint(enabled: true, host: "proxy.local", port: 8080))
}

@Test func parsesServiceOrderAndBuildsRevertCommands() {
    let services = NetworkSettingsParser.serviceOrder("(1) Wi-Fi\n(Hardware Port: Wi-Fi, Device: en0)\n(2) Ethernet\n(Hardware Port: Ethernet, Device: en1)\n")
    #expect(services.map(\.id) == ["Wi-Fi", "Ethernet"])
    let snapshot = NetworkSettingsSnapshot(services: [NetworkServiceSettings(service: "Wi-Fi", dns: DNSSettings(servers: ["1.1.1.1"]), proxy: ProxySettings(web: ProxyEndpoint(enabled: false, host: "", port: 0), secureWeb: ProxyEndpoint(enabled: true, host: "proxy", port: 443), automaticURL: nil, bypassDomains: []), mtu: 1500)], serviceOrder: ["Wi-Fi"])
    let commands = NetworkSettingsReverter.commands(for: snapshot)
    #expect(commands.contains(["-setdnsservers", "Wi-Fi", "1.1.1.1"]))
    #expect(commands.contains(["-setsecurewebproxystate", "Wi-Fi", "on"]))
    #expect(commands.last == ["-ordernetworkservices", "Wi-Fi"])
}
