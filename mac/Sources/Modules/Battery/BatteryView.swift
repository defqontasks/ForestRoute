import SwiftUI

struct BatteryView: View {
    @State private var snapshot = BatteryReader.snapshot()
    @AppStorage("forestRoute.battery.viewMode") private var savedMode = ToolkitViewMode.basic.rawValue
    private var mode: Binding<ToolkitViewMode> { Binding(get: { ToolkitViewMode(rawValue: savedMode) ?? .basic }, set: { savedMode = $0.rawValue }) }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            ToolkitPageHeader(title: "Battery", subtitle: "Local battery and power-adapter status.", mode: mode)
            HStack { Label(snapshot.adapterAttached == true ? "Power adapter attached" : "Battery status", systemImage: "circle.fill").font(ForestTheme.caption).foregroundStyle(ForestTheme.lime); Spacer(); Text("Updates approximately every 20 seconds").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted) }
            if mode.wrappedValue == .basic { basic } else { advanced }
            Spacer()
        }
        .task { while !Task.isCancelled { snapshot = BatteryReader.snapshot(); try? await Task.sleep(for: .seconds(20)) } }
        .forestModuleCard()
    }

    private var basic: some View { Group { HStack(spacing: 16) { Image(systemName: "battery.100.bolt").font(.system(size: 62)).foregroundStyle(ForestTheme.lime); VStack(alignment: .leading) { Text("BATTERY CHARGE").font(ForestTheme.caption).tracking(1); Text(snapshot.chargePercent.map { "\($0)%" } ?? "Not available").font(.system(size: 48, weight: .bold)); Label(snapshot.state ?? "Not available", systemImage: "bolt.fill").foregroundStyle(ForestTheme.lime) }; Spacer() }.padding(28).forestCard(); HStack(spacing: 12) { card("Battery health", snapshot.healthPercent.map { "\($0)%" } ?? "Not available"); card("Cycle count", snapshot.cycleCount.map(String.init) ?? "Not available") }; adapterCard } }
    private var advanced: some View { Group { HStack(spacing: 12) { card("Charge", snapshot.chargePercent.map { "\($0)%" } ?? "Not available"); card("Battery health", snapshot.healthPercent.map { "\($0)%" } ?? "Not available"); card("Cycle count", snapshot.cycleCount.map(String.init) ?? "Not available") }; HStack(alignment: .top, spacing: 12) { VStack(alignment: .leading, spacing: 12) { Text("Battery capacity").font(ForestTheme.heading); row("Design capacity", capacity(snapshot.designCapacity)); ForestMeter(fraction: 1); row("Full-charge capacity", capacity(snapshot.fullChargeCapacity)); ForestMeter(fraction: healthFraction); Divider(); HStack { row("Capacity retained", snapshot.healthPercent.map { "\($0)%" } ?? "Not available"); Spacer(); row("Capacity difference", difference) } }.padding(14).forestCard(); adapterCard }; Label("Per-app energy usage is omitted because macOS does not provide a public API for this information.", systemImage: "info.circle").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted).padding(10).forestCard() } }
    private var adapterCard: some View { VStack(alignment: .leading, spacing: 10) { Text("Power adapter").font(ForestTheme.heading); row("Connection", snapshot.adapterAttached == true ? "Connected" : snapshot.adapterAttached == false ? "Not attached" : "Not available"); row("Adapter wattage", snapshot.adapterWatts.map { "\($0) W" } ?? "Not available"); row("Charging state", snapshot.state ?? "Not available"); row("Current charge", snapshot.chargePercent.map { "\($0)%" } ?? "Not available") }.frame(maxWidth: .infinity, alignment: .leading).padding(14).forestCard() }
    private var healthFraction: Double? { snapshot.healthPercent.map { Double($0) / 100 } }
    private var difference: String { guard let design = snapshot.designCapacity, let full = snapshot.fullChargeCapacity else { return "Not available" }; return "\(max(0, design - full)) mAh" }

    private func card(_ label: String, _ value: String) -> some View {
        VStack(alignment: .leading, spacing: 6) { Text(label).font(ForestTheme.caption).foregroundStyle(ForestTheme.muted); Text(value).font(ForestTheme.value) }
            .frame(maxWidth: .infinity, alignment: .leading).padding(14).forestCard()
    }
    private func row(_ label: String, _ value: String) -> some View { HStack { Text(label).foregroundStyle(ForestTheme.muted); Spacer(); Text(value).monospacedDigit() } }
    private func capacity(_ value: Int?) -> String { value.map { "\($0) mAh" } ?? "Not available" }
}
