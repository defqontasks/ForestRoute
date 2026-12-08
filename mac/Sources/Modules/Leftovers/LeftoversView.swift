import AppKit
import SwiftUI

struct LeftoversView: View {
    @ObservedObject var model: LeftoversModel
    @State private var confirmationSheet = TrashConfirmationSheet()

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 10) {
                Spacer(minLength: 0)
                Button {
                    model.startOrStopScan()
                } label: {
                    Label(model.isScanning ? "Stop" : "Scan", systemImage: model.isScanning ? "stop.fill" : "magnifyingglass")
                }
                .buttonStyle(ForestActionStyle(prominent: !model.isScanning))
            }
            .padding(.horizontal, 14)
            .padding(.top, 12)
            VStack(alignment: .leading, spacing: 6) {
                if let progress = model.progress {
                    scanProgress(progress)
                }
                if let result = model.result {
                    let bytes = ByteFormatting.string(for: result.groups.reduce(0) { $0 + $1.bytes })
                    Text("\(result.groups.count) probable app groups · \(bytes) on disk")
                        .font(.headline)
                }
                Text("Matches are estimates. Review each path before moving it to Trash. Some folders require Full Disk Access.")
                    .foregroundStyle(.secondary)
                if let skipped = model.result?.skippedLocations, !skipped.isEmpty {
                    skippedLocations(skipped)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding()
            Divider()
            if let groups = model.result?.groups, !groups.isEmpty {
                HStack {
                    Text("Probable app")
                    Spacer()
                    Text("On disk").frame(width: 90, alignment: .trailing)
                    Text("Risk").frame(width: 32)
                    Text("Actions").frame(width: 88)
                }
                .font(.caption)
                .foregroundStyle(.secondary)
                .padding(.horizontal, 20)
                .padding(.vertical, 6)
                List(groups) { group in
                    DisclosureGroup {
                        ForEach(group.members) { item in
                            itemRow(item)
                        }
                    } label: {
                        groupRow(group)
                    }
                }
                .listStyle(.inset)
            } else if !model.isScanning {
                ContentUnavailableView(
                    model.result == nil ? "Scan for Leftovers" : "No Probable Leftovers",
                    systemImage: "shippingbox"
                )
            } else {
                Spacer()
            }
        }
        .forestModuleCard()
        .alert("Leftovers", isPresented: Binding(
            get: { model.errorMessage != nil },
            set: { if !$0 { model.errorMessage = nil } }
        )) {
            Button("OK") { model.errorMessage = nil }
        } message: {
            Text(model.errorMessage ?? "")
        }
    }

    private func skippedLocations(_ skipped: [SkippedLeftoverLocation]) -> some View {
        DisclosureGroup {
            ScrollView {
                VStack(alignment: .leading, spacing: 6) {
                    ForEach(skipped, id: \.self) { location in
                        Text("\(location.url.path) — \(location.reason)")
                            .font(.caption)
                            .textSelection(.enabled)
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .frame(maxHeight: 120)
        } label: {
            VStack(alignment: .leading, spacing: 2) {
                Text("\(skipped.count) skipped locations. Reported sizes may be incomplete.")
                if skipped.contains(where: \.permissionDenied) {
                    Text("Access was denied for some paths.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
        }
    }

    @ViewBuilder private func scanProgress(_ progress: LeftoverScanner.Progress) -> some View {
        switch progress {
        case .installedApps:
            ProgressView("Finding installed apps…")
        case .libraryLocations:
            ProgressView("Checking Library locations…")
        case let .sizing(completed, total):
            ProgressView(value: Double(completed), total: Double(max(1, total))) {
                Text("Measuring \(completed) of \(total) paths…")
            }
        }
    }

    private func groupRow(_ group: SizedLeftoverGroup) -> some View {
        let details = group.group.reasons.joined(separator: "\n")
        return HStack(spacing: 8) {
            Text(group.group.displayName)
                .fontWeight(.semibold)
                .lineLimit(1)
                .help(group.group.guessedBundleID ?? group.group.displayName)
            Text(group.group.confidence.rawValue)
                .font(.caption)
                .padding(.horizontal, 6)
                .padding(.vertical, 2)
                .background(.quaternary, in: Capsule())
                .help(details)
            Spacer(minLength: 0)
            size(group.bytes, incomplete: group.members.contains(where: \.sizeIsIncomplete))
            riskIcon(group.members.map(risk).max { $0.level < $1.level })
            actionButtons(group.members, name: group.group.displayName)
        }
        .contextMenu { menu(group.members, name: group.group.displayName) }
    }

    private func itemRow(_ item: SizedLeftover) -> some View {
        HStack(spacing: 8) {
            VStack(alignment: .leading, spacing: 2) {
                Text(item.id.path)
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .help(item.id.path)
                Text("\(item.candidate.domain.rawValue) Library · \(item.candidate.kind.rawValue)")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer(minLength: 0)
            size(item.bytes, incomplete: item.sizeIsIncomplete)
            riskIcon(risk(item))
            actionButtons([item], name: item.candidate.name)
        }
        .contextMenu { menu([item], name: item.candidate.name) }
    }

    private func size(_ bytes: Int64, incomplete: Bool) -> some View {
        Text((incomplete ? "≥ " : "") + ByteFormatting.string(for: bytes))
            .monospacedDigit()
            .frame(width: 90, alignment: .trailing)
    }

    private func risk(_ item: SizedLeftover) -> DeleteRisk {
        DeleteRisk.classify(url: item.id, isDirectory: item.candidate.isDirectory, context: LocalDeleteRisk.context)
    }

    private func riskIcon(_ risk: DeleteRisk?) -> some View {
        let symbol: String
        let color: Color
        switch risk?.level ?? .safe {
        case .safe: (symbol, color) = ("checkmark.shield", ForestTheme.lime)
        case .caution: (symbol, color) = ("exclamationmark.triangle", ForestTheme.amber)
        case .danger: (symbol, color) = ("exclamationmark.octagon.fill", ForestTheme.danger)
        }
        let description = risk.map { "\($0.level.title). \($0.reason)" } ?? ""
        return Image(systemName: symbol)
            .foregroundStyle(color)
            .frame(width: 32)
            .help(description)
            .accessibilityLabel(description)
    }

    private func actionButtons(_ items: [SizedLeftover], name: String) -> some View {
        HStack(spacing: 8) {
            Button { reveal(items) } label: { Label("Reveal in Finder", systemImage: "folder") }
                .help("Reveal in Finder")
            Button { copy(items) } label: { Label("Copy Path", systemImage: "doc.on.doc") }
                .help(items.count == 1 ? "Copy Path" : "Copy Paths")
            Button { requestTrash(items, name: name) } label: { Label("Move to Trash", systemImage: "trash") }
                .help("Move to Trash…")
                .disabled(model.isScanning)
        }
        .labelStyle(.iconOnly)
        .buttonStyle(.borderless)
        .frame(width: 88)
    }

    @ViewBuilder private func menu(_ items: [SizedLeftover], name: String) -> some View {
        Button("Reveal in Finder") { reveal(items) }
        Button(items.count == 1 ? "Copy Path" : "Copy Paths") { copy(items) }
        Divider()
        Button("Move to Trash…") { requestTrash(items, name: name) }
            .disabled(model.isScanning)
    }

    private func reveal(_ items: [SizedLeftover]) {
        NSWorkspace.shared.activateFileViewerSelecting(items.map(\.id))
    }

    private func copy(_ items: [SizedLeftover]) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(items.map { $0.id.path }.joined(separator: "\n"), forType: .string)
    }

    private func requestTrash(_ items: [SizedLeftover], name: String) {
        guard !model.isScanning, let snapshot = model.snapshotID, let window = NSApp.keyWindow,
              let highestRisk = items.map({ ($0, LeftoversModel.liveRisk(for: $0)) })
                .max(by: { $0.1.level < $1.1.level })
        else { return }
        let bytes = items.reduce(0) { $0 + $1.bytes }
        let sizePrefix = items.contains(where: \.sizeIsIncomplete) ? "At least " : ""
        let size = sizePrefix + ByteFormatting.string(for: bytes)
        let details = items.count == 1 ? "\(items[0].id.path)\n\(size)"
            : "\(name) · \(items.count) paths · \(size)\n\nReview the paths in this group.\n\(highestRisk.0.id.path)"
        confirmationSheet.present(risk: highestRisk.1, details: details, in: window) { confirmation in
            model.moveToTrash(items, snapshot: snapshot, confirmation: confirmation)
        }
    }
}
