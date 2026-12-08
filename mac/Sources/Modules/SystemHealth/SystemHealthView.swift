import SwiftUI

struct SystemHealthView: View {
    @StateObject private var model = SystemHealthModel()
    @State private var query = ""
    @State private var sort: SystemProcessSort = .cpu
    @State private var userScope = "All users"
    @State private var pendingAction: ProcessAction?
    @AppStorage("forestRoute.systemHealth.viewMode") private var savedMode = ToolkitViewMode.basic.rawValue
    private var mode: Binding<ToolkitViewMode> { Binding(get: { ToolkitViewMode(rawValue: savedMode) ?? .basic }, set: { savedMode = $0.rawValue }) }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            ToolkitPageHeader(title: "System Health", subtitle: "Live, on-device system activity.", mode: mode)
            HStack { Label("Live activity", systemImage: "circle.fill").font(ForestTheme.caption).foregroundStyle(ForestTheme.lime); Spacer(); Text("On-device metrics").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted) }
            HStack(spacing: 12) {
                metric("CPU", value: String(format: "%.0f%%", model.snapshot.cpuPercent), history: model.cpuHistory.values)
                metric("Memory", value: "\(SizeFormatter.string(for: model.snapshot.memoryUsedBytes)) / \(SizeFormatter.string(for: model.snapshot.memoryTotalBytes))", history: model.memoryHistory.values)
                metric("Disk I/O", value: "R \(rate(model.snapshot.diskReadBytesPerSecond)) · W \(rate(model.snapshot.diskWriteBytesPerSecond))", history: model.diskHistory.values)
                metric("Network", value: "↓ \(rate(model.snapshot.networkReceiveBytesPerSecond)) · ↑ \(rate(model.snapshot.networkSendBytesPerSecond))", history: model.networkHistory.values)
            }
            driveList
            if mode.wrappedValue == .advanced { processTable }
            HStack(spacing: 6) {
                Image(systemName: "info.circle")
                Text(mode.wrappedValue == .advanced ? "SMART health and drive temperatures are not available without additional permission. Quit and Force Quit require confirmation; unsaved work may be lost." : "Drive usage reflects available volume information. Activity metrics are shown only when available.")
            }
            .font(ForestTheme.caption).foregroundStyle(ForestTheme.muted).frame(maxWidth: .infinity, alignment: .leading)
        }
        .task { model.refresh() }
        .task { while !Task.isCancelled { try? await Task.sleep(for: .seconds(1)); model.refresh() } }
        .confirmationDialog(pendingAction?.title ?? "", isPresented: Binding(get: { pendingAction != nil }, set: { if !$0 { pendingAction = nil } })) {
            if let action = pendingAction {
                Button(action.force ? "Force Quit" : "Quit", role: .destructive) { model.terminate(action.process, force: action.force); pendingAction = nil }
                Button("Cancel", role: .cancel) { pendingAction = nil }
            }
        } message: { Text(pendingAction?.message ?? "") }
        .forestModuleCard()
    }

    private var processTable: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack { Text("Processes").font(ForestTheme.heading); Spacer(); Picker("Sort", selection: $sort) { ForEach(SystemProcessSort.allCases) { Text($0.rawValue.capitalized).tag($0) } }.labelsHidden(); TextField("Filter processes by name…", text: $query).textFieldStyle(.roundedBorder).frame(width: 240); Picker("Users", selection: $userScope) { ForEach(processUsers, id: \.self) { Text($0).tag($0) } }.frame(width: 110) }
            Table(filteredProcesses) {
                TableColumn("Name") { Text($0.name).lineLimit(1) }
                TableColumn("PID") { Text(String($0.id)).monospacedDigit() }.width(55)
                TableColumn("CPU") { Text(String(format: "%.1f%%", $0.cpuPercent)).monospacedDigit() }.width(65)
                TableColumn("Memory") { Text(SizeFormatter.string(for: $0.memoryBytes)).monospacedDigit() }.width(85)
                TableColumn("User") { Text($0.user).lineLimit(1) }.width(85)
                TableColumn("") { process in Menu { Button("Quit…") { pendingAction = ProcessAction(process: process, force: false) }; Button("Force Quit…", role: .destructive) { pendingAction = ProcessAction(process: process, force: true) } } label: { Image(systemName: "ellipsis.circle") }.menuStyle(.borderlessButton) }.width(32)
            }
        }
        .padding(14).forestCard()
    }

    private var processUsers: [String] { ["All users"] + Array(Set(model.snapshot.processes.map(\.user))).sorted() }
    private var filteredProcesses: [SystemProcess] {
        SystemHealthFiltering.processes(model.snapshot.processes.filter { userScope == "All users" || $0.user == userScope }, matching: query, sort: sort)
    }

    private var driveList: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("Drives").font(ForestTheme.heading)
            ForEach(model.snapshot.drives) { drive in
                VStack(alignment: .leading, spacing: 5) { HStack { Text(drive.name).lineLimit(1); Spacer(); Text("\(Int(drive.usedFraction * 100))%") }; ForestMeter(fraction: drive.usedFraction); Text("\(SizeFormatter.string(for: drive.usedBytes)) used · \(SizeFormatter.string(for: drive.availableBytes)) free").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted) }
            }
        }.padding(14).forestCard()
    }

    private func metric(_ title: String, value: String, history: [Double]) -> some View {
        VStack(alignment: .leading, spacing: 6) { Label(title, systemImage: icon(for: title)).font(ForestTheme.caption).foregroundStyle(ForestTheme.muted); Text(value).font(ForestTheme.value).lineLimit(2); HealthSparkline(values: history) }.frame(maxWidth: .infinity, alignment: .leading).padding(12).forestCard()
    }
    private func icon(for title: String) -> String { ["CPU": "cpu", "Memory": "memorychip", "Disk I/O": "internaldrive", "Network": "wifi"][title] ?? "chart.line.uptrend.xyaxis" }
    private func rate(_ value: Double?) -> String { value.map { SizeFormatter.string(for: Int64($0)) + "/s" } ?? "Not available" }
}

private struct ProcessAction { let process: SystemProcess; let force: Bool; var title: String { force ? "Force Quit \(process.name)?" : "Quit \(process.name)?" }; var message: String { force ? "This immediately stops the process and may lose unsaved work." : "ForestRoute will ask the process to quit." } }

private struct HealthSparkline: View { let values: [Double]; var body: some View { GeometryReader { geo in Path { path in guard !values.isEmpty else { return }; for (index, value) in values.enumerated() { let point = CGPoint(x: geo.size.width * CGFloat(index) / CGFloat(max(1, values.count - 1)), y: geo.size.height * (1 - min(100, max(0, value)) / 100)); index == 0 ? path.move(to: point) : path.addLine(to: point) } }.stroke(ForestTheme.lime, lineWidth: 1.5) }.frame(height: 26) } }
