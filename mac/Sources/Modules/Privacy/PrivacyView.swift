import AppKit
import SwiftUI

struct PrivacyView: View {
    @ObservedObject var model: PrivacyModel
    @State private var trashConfirmation = TrashConfirmationSheet()
    @State private var showSecureConfirmation = false
    @AppStorage("forestRoute.privacy.viewMode") private var savedMode = ToolkitViewMode.basic.rawValue
    private var mode: Binding<ToolkitViewMode> { Binding(get: { ToolkitViewMode(rawValue: savedMode) ?? .basic }, set: { savedMode = $0.rawValue }) }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            ToolkitPageHeader(title: "Privacy", subtitle: "Offline preview only. Nothing is selected automatically.", mode: mode)
            HStack(spacing: 10) {
                Text("Offline preview only. Nothing is selected automatically.")
                    .font(ForestTheme.caption).foregroundStyle(ForestTheme.muted)
                Spacer()
                Button { model.refresh() } label: { Label(model.isScanning ? "Stop" : "Refresh", systemImage: model.isScanning ? "stop.fill" : "arrow.clockwise") }
                    .buttonStyle(ForestActionStyle(prominent: !model.isScanning)).disabled(model.isWorking)
                Button("Move to Trash…", action: requestTrash).buttonStyle(ForestActionStyle())
                    .disabled(model.selectedItems.isEmpty || model.isScanning || model.isWorking)
                if mode.wrappedValue == .advanced {
                    Button("Secure Delete…") { showSecureConfirmation = true }
                        .buttonStyle(ForestActionStyle())
                        .disabled(model.selectedItems.isEmpty || model.isScanning || model.isWorking)
                }
            }
            .padding(14)
            FullDiskAccessBanner(permissionDenied: model.result?.issues.contains(where: \.permissionDenied) == true)
                .padding(.horizontal, 14)
            if model.isScanning || model.isWorking { ProgressView(model.isWorking ? "Cleaning selected items…" : "Checking browser data…").padding(10) }
            if let result = model.result { if mode.wrappedValue == .basic { basicPreview(result) } else { advancedPreview(result) } }
            else if !model.isScanning { ContentUnavailableView("Preview Privacy Cleanup", systemImage: "hand.raised") }
            else { Spacer() }
        }
        .forestModuleCard()
        .task { if model.result == nil && !model.isScanning { model.refresh() } }
        .alert("Privacy", isPresented: Binding(get: { model.errorMessage != nil }, set: { if !$0 { model.errorMessage = nil } })) { Button("OK") { model.errorMessage = nil } } message: { Text(model.errorMessage ?? "") }
        .confirmationDialog("Secure Delete Selected Items?", isPresented: $showSecureConfirmation, titleVisibility: .visible) {
            Button("Secure Delete", role: .destructive) { requestSecureDelete() }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text("This overwrites then unlinks the selected files. It cannot be undone and is not a full-disk wipe; SSDs, APFS snapshots, backups, and browser copies may retain data.")
        }
    }

    private func basicPreview(_ result: PrivacyCleanupScan) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 14) { Image(systemName: "checkmark.shield").font(.system(size: 28)).foregroundStyle(ForestTheme.lime); VStack(alignment: .leading) { Text("BROWSER DATA PREVIEW").font(ForestTheme.caption).tracking(1); Text(ByteFormatting.string(for: result.items.reduce(0) { $0 + $1.bytes })).font(.system(size: 28, weight: .bold)); Text("Across \(Set(result.items.map { $0.kind.browser }).count) browsers · \(result.items.reduce(0) { $0 + $1.count }) items found").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted) }; Spacer() }.padding(16).forestCard()
            Text("Review browser data").font(ForestTheme.heading)
            LazyVGrid(columns: [GridItem(.flexible()), GridItem(.flexible())], spacing: 12) { ForEach(Array(Dictionary(grouping: result.items, by: { $0.kind.browser }).keys.sorted()), id: \.self) { browser in browserCard(browser, items: result.items.filter { $0.kind.browser == browser }) } }
            selectionBar
            Label("Nothing is selected automatically. Full Disk Access may be required. Cleanup moves selected items to Trash only after confirmation.", systemImage: "info.circle").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted).padding(10).forestCard()
        }
    }

    private func advancedPreview(_ result: PrivacyCleanupScan) -> some View {
        List {
            Section("Browser data") {
                ForEach(result.items) { item in row(item) }
                if result.items.isEmpty { Text("No supported browser cache or history files were found.").foregroundStyle(.secondary) }
            }
            Section("Recent Items") {
                Text(result.recentItemsMessage).font(ForestTheme.caption).foregroundStyle(ForestTheme.muted)
            }
            if !result.issues.isEmpty { Section("Some locations could not be read") { ForEach(Array(result.issues), id: \.self) { Text("\($0.path) — \($0.message)").font(.caption).textSelection(.enabled) } } }
        }.listStyle(.inset)
    }

    private func browserCard(_ browser: String, items: [PrivacyCleanupItem]) -> some View { VStack(alignment: .leading, spacing: 9) { Text(browser).font(ForestTheme.heading); Divider(); ForEach(items) { row($0) } }.padding(14).forestCard() }
    private var selectionBar: some View { HStack { Image(systemName: "trash").foregroundStyle(ForestTheme.lime); VStack(alignment: .leading) { Text("\(model.selectedItems.count) items selected").fontWeight(.semibold); Text("\(ByteFormatting.string(for: model.selectedItems.reduce(0) { $0 + $1.bytes })) selected · review your choices before moving items to Trash").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted) }; Spacer(); Button("Move to Trash…", action: requestTrash).buttonStyle(ForestActionStyle(prominent: true)).disabled(model.selectedItems.isEmpty || model.isScanning || model.isWorking) }.padding(12).forestCard() }

    private func row(_ item: PrivacyCleanupItem) -> some View {
        HStack {
            Toggle(isOn: Binding(get: { model.selection.contains(item.id) }, set: { if $0 { model.selection.insert(item.id) } else { model.selection.remove(item.id) } })) {
                VStack(alignment: .leading) { Text(item.kind.rawValue); Text(item.url.path).font(.caption).foregroundStyle(.secondary).lineLimit(1) }
            }.toggleStyle(.checkbox).disabled(model.isScanning || model.isWorking)
            Spacer()
            Text("\(item.count) \(item.count == 1 ? "item" : "items")").font(.caption).foregroundStyle(.secondary)
            Text(ByteFormatting.string(for: item.bytes)).monospacedDigit().frame(minWidth: 80, alignment: .trailing)
        }.help(item.url.path)
    }

    private func requestTrash() {
        let items = model.selectedItems
        guard let snapshot = model.snapshotID, let window = NSApp.keyWindow,
              let risk = items.map(\.risk).max(by: { $0.level < $1.level }) else { return }
        let bytes = ByteFormatting.string(for: items.reduce(0) { $0 + $1.bytes })
        trashConfirmation.present(risk: risk, details: "\(items.count) selected items · \(bytes) on disk", in: window) { model.moveToTrash(items, snapshot: snapshot, confirmation: $0) }
    }

    private func requestSecureDelete() {
        guard let snapshot = model.snapshotID else { return }
        model.secureDelete(model.selectedItems, snapshot: snapshot)
    }
}
