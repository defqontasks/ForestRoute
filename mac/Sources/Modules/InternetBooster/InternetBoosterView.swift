import SwiftUI

struct InternetBoosterView: View {
    @StateObject private var model = NetworkSettingsModel()
    @State private var selectedService = ""
    @State private var dnsText = ""
    @State private var web = ProxyEndpoint(enabled: false, host: "", port: 0)
    @State private var secure = ProxyEndpoint(enabled: false, host: "", port: 0)
    @State private var mtuText = ""
    @State private var orderedServices: [String] = []
    @State private var latencyHost = ""
    @State private var pending: PendingNetworkChange?
    @AppStorage("forestRoute.internetBooster.viewMode") private var savedMode = ToolkitViewMode.basic.rawValue
    private var mode: Binding<ToolkitViewMode> { Binding(get: { ToolkitViewMode(rawValue: savedMode) ?? .basic }, set: { savedMode = $0.rawValue }) }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 14) {
                ToolkitPageHeader(title: "Internet Booster", subtitle: "Local network settings, explained without performance claims.", mode: mode)
                if mode.wrappedValue == .basic { basicContent } else { advancedContent }
            }
            .padding(14)
        }
        .task { model.refresh() }
        .onChange(of: model.settings) { _, _ in loadSelection() }
        .confirmationDialog(pending?.title ?? "", isPresented: Binding(get: { pending != nil }, set: { if !$0 { pending = nil } })) {
            Button(pending?.button ?? "Apply", role: pending?.destructive == true ? .destructive : nil) { performPending(); pending = nil }
            Button("Cancel", role: .cancel) { pending = nil }
        } message: { Text(pending?.message ?? "") }
        .alert("Internet Booster", isPresented: Binding(get: { model.message != nil }, set: { if !$0 { model.message = nil } })) { Button("OK", role: .cancel) {} } message: { Text(model.message ?? "") }
        .forestModuleCard()
    }

    private var basicContent: some View { Group { HStack { Spacer(); Button { model.refresh() } label: { Label("Refresh", systemImage: "arrow.clockwise") }.buttonStyle(ForestActionStyle()) }; if let current { HStack(spacing: 16) { Image(systemName: "wifi").font(.system(size: 32)).foregroundStyle(.cyan); VStack(alignment: .leading) { Text("NETWORK CONFIGURATION").font(ForestTheme.caption).tracking(1); Text("Local network settings").font(.system(size: 22, weight: .bold)); Text("Inspect your current DNS configuration without contacting an external service.").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted) }; Spacer() }.padding(18).forestCard(); servicePicker; basicDNS(current); basicFlush }; Label("All settings are local. ForestRoute does not contact a network service unless you explicitly start a test. Changes require confirmation and may require administrator authorisation.", systemImage: "info.circle").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted).padding(10).forestCard() } }
    private var advancedContent: some View { Group { HStack { servicePicker; Spacer(); Button { model.refresh() } label: { Label("Refresh", systemImage: "arrow.clockwise") }.buttonStyle(ForestActionStyle()); Button("Revert Last Change…") { pending = .revert }.buttonStyle(ForestActionStyle()).disabled(model.settings.isEmpty) }; if let current { HStack(alignment: .top, spacing: 14) { VStack(spacing: 14) { dnsCard(current); proxyCard(current); connectionCard(current) }.frame(maxWidth: .infinity); VStack(spacing: 14) { orderCard; latencyCard }.frame(maxWidth: .infinity) } }; Label("Every apply, flush or revert opens “Confirm Network Change”. Administrator authorisation may be required. Low Data Mode and Wi-Fi link details are unavailable through a public API.", systemImage: "info.circle").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted).padding(10).forestCard() } }

    private func basicDNS(_ current: NetworkServiceSettings) -> some View { VStack(alignment: .leading, spacing: 10) { Text("DNS servers").font(ForestTheme.heading); Text("Currently configured for the selected network service.").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted); if current.dns.servers.isEmpty { Text("Network supplied DNS").foregroundStyle(ForestTheme.muted) } else { ForEach(current.dns.servers, id: \.self) { server in Label(server, systemImage: "server.rack") .font(ForestTheme.value) } }; Text("Read-only in Basic view. Use Advanced to edit DNS settings.").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted) }.padding(14).forestCard() }
    private var basicFlush: some View { HStack { VStack(alignment: .leading) { Text("DNS cache").font(ForestTheme.heading); Text("Clear cached name lookups using dscacheutil and mDNSResponder. This does not change your DNS servers.").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted) }; Spacer(); Button("Flush DNS Cache…") { pending = .flush }.buttonStyle(ForestActionStyle(prominent: true)) }.padding(14).forestCard() }

    private var current: NetworkServiceSettings? { model.settings[selectedService] }
    private var servicePicker: some View { HStack { Text("Network service").foregroundStyle(ForestTheme.muted); Picker("Network service", selection: $selectedService) { ForEach(model.services) { Text($0.id).tag($0.id) } }.labelsHidden().frame(maxWidth: 280, alignment: .leading); Spacer() }.padding(12).forestCard() }

    private func dnsCard(_ current: NetworkServiceSettings) -> some View { section("DNS Servers", "DNS translates site names into addresses. Empty means use the DNS supplied by your network.") { TextField("DNS servers, separated by commas", text: $dnsText).textFieldStyle(.roundedBorder); Button("Set DNS…") { pending = .dns(service: current.service, text: dnsText) }.buttonStyle(ForestActionStyle()) } }
    private func proxyCard(_ current: NetworkServiceSettings) -> some View { section("Proxy Settings", "A proxy sends web traffic through another server. Automatic proxy and bypass settings are shown but not changed here.") { Toggle("Use HTTP proxy", isOn: $web.enabled); proxyFields(host: $web.host, port: $web.port); Toggle("Use HTTPS proxy", isOn: $secure.enabled); proxyFields(host: $secure.host, port: $secure.port); if let automatic = current.proxy.automaticURL { Text("Automatic proxy: \(automatic)").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted) }; if !current.proxy.bypassDomains.isEmpty { Text("Bypass: \(current.proxy.bypassDomains.joined(separator: ", "))").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted) }; Button("Set Proxies…") { pending = .proxy(service: current.service, web: web, secure: secure) }.buttonStyle(ForestActionStyle()) } }
    private func connectionCard(_ current: NetworkServiceSettings) -> some View { section("Connection Details", "MTU is the largest network packet this service uses. Low Data Mode and Wi-Fi link details are not exposed by a dependable public API here.") { HStack { Text("MTU").foregroundStyle(ForestTheme.muted); TextField("MTU", text: $mtuText).textFieldStyle(.roundedBorder).frame(width: 100); Button("Set MTU…") { if let mtu = Int(mtuText), mtu >= 576, mtu <= 9000 { pending = .mtu(service: current.service, mtu: mtu) } else { model.message = "Enter an MTU from 576 to 9000." } }.buttonStyle(ForestActionStyle()) } } }
    private var orderCard: some View { section("Network Service Order", "macOS tries services in this order when more than one is available.") { ForEach(orderedServices, id: \.self) { name in HStack { Text(name); Spacer(); Button { move(name, -1) } label: { Image(systemName: "chevron.up") }.buttonStyle(.borderless); Button { move(name, 1) } label: { Image(systemName: "chevron.down") }.buttonStyle(.borderless) } }; Button("Set Service Order…") { pending = .order(orderedServices) }.buttonStyle(ForestActionStyle()) } }
    private var latencyCard: some View { section("Optional Latency Test", "This is off by default. It sends three ping requests only to the host you type; it does not use a built-in test provider.") { HStack { TextField("Host name or IP address", text: $latencyHost).textFieldStyle(.roundedBorder); Button("Test") { model.testLatency(host: latencyHost) }.buttonStyle(ForestActionStyle()) }; if let latency = model.latencyResult { Text(latency).font(ForestTheme.caption).textSelection(.enabled).foregroundStyle(ForestTheme.muted) } } }
    private func section<Content: View>(_ title: String, _ detail: String, @ViewBuilder content: () -> Content) -> some View { VStack(alignment: .leading, spacing: 9) { Text(title).font(ForestTheme.heading); Text(detail).font(ForestTheme.caption).foregroundStyle(ForestTheme.muted); content() }.padding(12).forestCard() }
    private func proxyFields(host: Binding<String>, port: Binding<Int>) -> some View { HStack { TextField("Server", text: host).textFieldStyle(.roundedBorder); TextField("Port", value: port, format: .number).textFieldStyle(.roundedBorder).frame(width: 76) } }
    private func loadSelection() { if selectedService.isEmpty { selectedService = model.services.first?.id ?? "" }; guard let current else { return }; dnsText = current.dns.servers.joined(separator: ", "); web = current.proxy.web; secure = current.proxy.secureWeb; mtuText = current.mtu.map(String.init) ?? ""; orderedServices = model.serviceOrder }
    private func move(_ service: String, _ offset: Int) { guard let index = orderedServices.firstIndex(of: service), orderedServices.indices.contains(index + offset) else { return }; orderedServices.swapAt(index, index + offset) }
    private func performPending() { guard let pending else { return }; switch pending { case let .dns(service, text): model.saveDNS(service: service, serversText: text); case let .proxy(service, web, secure): model.saveProxy(service: service, web: web, secure: secure); case let .mtu(service, mtu): model.saveMTU(service: service, mtu: mtu); case let .order(order): model.saveServiceOrder(order); case .flush: model.flushDNS(); case .revert: model.revert() } }
}

private enum PendingNetworkChange {
    case dns(service: String, text: String), proxy(service: String, web: ProxyEndpoint, secure: ProxyEndpoint), mtu(service: String, mtu: Int), order([String]), flush, revert
    var title: String { "Confirm Network Change" }
    var button: String { if case .flush = self { return "Flush Cache" }; if case .revert = self { return "Revert" }; return "Apply Change" }
    var destructive: Bool { if case .flush = self { return true }; return false }
    var message: String { switch self { case let .dns(service, text): return "Set DNS servers for \(service) to \(text.isEmpty ? "automatic (network supplied)" : text)."; case let .proxy(service, web, secure): return "Set HTTP proxy for \(service) to \(web.enabled ? "\(web.host):\(web.port)" : "off") and HTTPS proxy to \(secure.enabled ? "\(secure.host):\(secure.port)" : "off")."; case let .mtu(service, mtu): return "Set MTU for \(service) to \(mtu)."; case let .order(order): return "Set network service order to \(order.joined(separator: ", "))."; case .flush: return "Flush this Mac’s DNS cache by running dscacheutil -flushcache and sending HUP to mDNSResponder. macOS may ask for an administrator password."; case .revert: return "Restore the exact DNS, HTTP/HTTPS proxy, MTU, and service-order values saved before the last change. macOS may ask for an administrator password." } }
}
