import AppKit
import SwiftUI

struct StartupAppsView: View {
    @ObservedObject var context: AppContext
    @StateObject private var model = StartupAppsModel()
    @State private var startupSort: StartupItemSort = .label
    @State private var applicationSort: StartupApplicationSort = .name
    @State private var appQuery = ""
    @AppStorage("forestRoute.startupApps.viewMode") private var savedMode = ToolkitViewMode.basic.rawValue
    @State private var advancedTab = 0
    private var mode: Binding<ToolkitViewMode> { Binding(get: { ToolkitViewMode(rawValue: savedMode) ?? .basic }, set: { savedMode = $0.rawValue }) }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            ToolkitPageHeader(title: "Startup & Apps", subtitle: "Login items, launch services, and installed apps — on this Mac only.", mode: mode)
            HStack {
                Text("All information stays on this Mac.").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted)
                Spacer()
                Button { model.refresh() } label: { Label("Refresh", systemImage: "arrow.clockwise") }.buttonStyle(ForestActionStyle())
                    .disabled(model.isLoading)
            }
            if mode.wrappedValue == .basic { applicationHero; applicationsSection; leftoversFooter }
            else { advancedTabs; if advancedTab == 0 { applicationsSection } else { startupSummary; startupSection; startupHonesty } }
        }
        .task { model.refresh() }
        .alert("Startup & Apps", isPresented: Binding(get: { model.message != nil }, set: { if !$0 { model.message = nil } })) {
            Button("OK", role: .cancel) { model.message = nil }
        } message: { Text(model.message ?? "") }
        .forestModuleCard()
    }

    private var applicationHero: some View {
        HStack(spacing: 16) { Image(systemName: "square.grid.2x2").font(.system(size: 30)).foregroundStyle(ForestTheme.lime).frame(width: 58, height: 58).background(ForestTheme.lime.opacity(0.13), in: ForestTheme.controlShape); VStack(alignment: .leading) { Text("APPLICATION LIBRARY").font(ForestTheme.caption).tracking(1); Text("\(model.applications.count) installed applications").font(.system(size: 25, weight: .bold)); Text("Browse local apps and see when they were last used.").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted) }; Spacer() }
            .padding(18).forestCard()
    }

    private var advancedTabs: some View { Picker("Section", selection: $advancedTab) { Text("Installed Applications").tag(0); Text("Startup Items").tag(1) }.pickerStyle(.segmented).frame(maxWidth: 310) }
    private var startupSummary: some View { HStack(spacing: 12) { startupChip("Loaded", model.startupItems.filter { $0.isLoaded == true }.count, "power"); startupChip("Not loaded", model.startupItems.filter { $0.isLoaded == false }.count, "clock"); startupChip("Unknown", model.startupItems.filter { $0.isLoaded == nil }.count, "info.circle") } }
    private func startupChip(_ label: String, _ count: Int, _ icon: String) -> some View { HStack { Image(systemName: icon).foregroundStyle(ForestTheme.lime); VStack(alignment: .leading) { Text(label).font(ForestTheme.caption).foregroundStyle(ForestTheme.muted); Text("\(count)").font(.system(size: 22, weight: .bold)) }; Spacer() }.padding(12).forestCard() }
    private var leftoversFooter: some View { HStack { Image(systemName: "square.stack.3d.up").foregroundStyle(ForestTheme.lime); VStack(alignment: .leading) { Text("Looking for files left behind by apps?").fontWeight(.semibold); Text("ForestRoute does not uninstall applications here.").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted) }; Spacer(); Button("Open Leftovers") { context.selectedModuleID = LeftoversModule().id }.buttonStyle(ForestActionStyle(prominent: true)) }.padding(12).forestCard() }
    private var startupHonesty: some View { VStack(spacing: 8) { Text("System agents and daemons: Admin… requests administrator authorization. A privileged helper is still required to apply changes.").font(ForestTheme.caption).forestWarning(); Label("Other login items may be missing because macOS does not provide a public API to list them all.", systemImage: "info.circle").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted).frame(maxWidth: .infinity, alignment: .leading).padding(10).forestCard() } }

    private var startupSection: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("Startup Items").font(ForestTheme.heading)
                Spacer()
                Picker("Sort", selection: $startupSort) {
                    ForEach(StartupItemSort.allCases) { Text($0.rawValue.capitalized).tag($0) }
                }.labelsHidden()
            }
            Table(StartupItemOrdering.sorted(model.startupItems, by: startupSort)) {
                TableColumn("Label") { Text($0.label).lineLimit(1) }.width(min: 160, ideal: 230)
                TableColumn("Location") { Text($0.location.rawValue).foregroundStyle(ForestTheme.muted) }.width(135)
                TableColumn("Loaded") { Text(stateText($0.isLoaded)).foregroundStyle(stateColor($0.isLoaded)) }.width(75)
                TableColumn("Path") { Text($0.url.path).lineLimit(1).truncationMode(.middle).foregroundStyle(ForestTheme.muted) }
                TableColumn("") { item in
                    if item.location.requiresAdministrator {
                        Button("Admin…") { model.requestAdministrator(for: item) }.buttonStyle(.borderless)
                    } else {
                        Toggle("Enabled", isOn: Binding(get: { item.isLoaded == true }, set: { model.setEnabled($0, for: item) }))
                            .labelsHidden().disabled(item.isLoaded == nil)
                    }
                }.width(70)
            }
            Text("ForestRoute can change its own login item and user launch services. Other login items are not exposed by a public listing API. System services request administrator authorization but require a privileged helper to change.")
                .font(ForestTheme.caption).foregroundStyle(ForestTheme.muted)
        }
        .padding(12).frame(height: 300).forestCard()
    }

    private var applicationsSection: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("Installed Applications").font(ForestTheme.heading)
                Spacer()
                TextField("Filter apps", text: $appQuery).textFieldStyle(.roundedBorder).frame(width: 180)
                Picker("Sort", selection: $applicationSort) {
                    ForEach(StartupApplicationSort.allCases) { Text($0.title).tag($0) }
                }.labelsHidden()
                if mode.wrappedValue == .advanced { Button("Open Leftovers") { context.selectedModuleID = LeftoversModule().id }.buttonStyle(ForestActionStyle()) }
            }
            Table(StartupApplicationOrdering.sorted(filteredApps, by: applicationSort)) {
                TableColumn("Name") { Text($0.name).lineLimit(1) }.width(min: 150, ideal: 220)
                TableColumn("Size") { Text(SizeFormatter.string(for: $0.size)).monospacedDigit() }.width(92)
                TableColumn("Last Used") { Text(dateText($0.lastUsed)).foregroundStyle(ForestTheme.muted) }.width(115)
                TableColumn("Path") { Text($0.url.path).lineLimit(1).truncationMode(.middle).foregroundStyle(ForestTheme.muted) }
                TableColumn("") { app in Button { NSWorkspace.shared.activateFileViewerSelecting([app.url]) } label: { Image(systemName: "folder") }.buttonStyle(.borderless) }.width(32)
            }
            Text("Last Used uses local bundle metadata when Spotlight’s last-used date is unavailable. Reveal opens Finder; app removal is intentionally not available here.")
                .font(ForestTheme.caption).foregroundStyle(ForestTheme.muted)
        }
        .padding(12).frame(minHeight: 260).forestCard()
    }

    private var filteredApps: [StartupApplication] {
        guard !appQuery.isEmpty else { return model.applications }
        return model.applications.filter { $0.name.localizedCaseInsensitiveContains(appQuery) || $0.url.path.localizedCaseInsensitiveContains(appQuery) }
    }

    private func stateText(_ state: Bool?) -> String { state == true ? "Loaded" : state == false ? "Not loaded" : "Unknown" }
    private func stateColor(_ state: Bool?) -> Color { state == true ? ForestTheme.lime : state == false ? ForestTheme.muted : ForestTheme.amber }
    private func dateText(_ date: Date?) -> String { date.map { $0.formatted(date: .abbreviated, time: .omitted) } ?? "Not available" }
}
