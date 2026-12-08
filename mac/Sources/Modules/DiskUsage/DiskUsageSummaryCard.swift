import SwiftUI

struct DiskUsageSummaryCard: View {
    let rootURL: URL?
    let summary: ScanSummary?
    let isScanning: Bool
    @State private var volume: Volume?

    private struct Volume {
        let root: URL
        let total: Int64
        let free: Int64

        var used: Int64 { total - free }
        var fraction: Double { PercentFormatter.fraction(for: used, of: total) }

        init?(root: URL) {
            guard let attributes = try? FileManager.default.attributesOfFileSystem(forPath: root.path),
                  let total = (attributes[.systemSize] as? NSNumber)?.int64Value, total > 0,
                  let free = (attributes[.systemFreeSize] as? NSNumber)?.int64Value else { return nil }
            self.root = root
            self.total = total
            self.free = min(max(free, 0), total)
        }
    }

    var body: some View {
        let volume = volume.flatMap { $0.root == rootURL ? $0 : nil }
        let root = summary?.root
        let used = volume.map { SizeFormatter.string(for: $0.used) } ?? "—"
        let free = volume.map { SizeFormatter.string(for: $0.free) } ?? "—"
        let usage = volume.map { PercentFormatter.string(for: $0.used, of: $0.total) } ?? "—"
        let name = rootURL.map { FileManager.default.displayName(atPath: $0.path) } ?? "No location selected"

        HStack(spacing: 28) {
            ZStack {
                Circle().stroke(ForestTheme.track, lineWidth: 13)
                Circle()
                    .trim(from: 0, to: volume?.fraction ?? 0)
                    .stroke(ForestTheme.gloss, style: StrokeStyle(lineWidth: 13, lineCap: .round))
                    .rotationEffect(.degrees(-90))
                VStack(spacing: 5) {
                    Image(systemName: "internaldrive").foregroundStyle(ForestTheme.muted)
                        .accessibilityHidden(true)
                    Text(SizeFormatter.string(for: root?.logicalSize ?? 0))
                        .font(ForestTheme.heading)
                    Text("Total Size").font(ForestTheme.caption).foregroundStyle(ForestTheme.muted)
                }
            }
            .frame(width: 126, height: 126)
            .accessibilityElement(children: .combine)

            VStack(alignment: .leading, spacing: 12) {
                VStack(alignment: .leading, spacing: 4) {
                    Label(name, systemImage: "internaldrive").font(ForestTheme.heading)
                        .lineLimit(1)
                    if let volume {
                        Text("\(used) used of \(SizeFormatter.string(for: volume.total)) (\(usage))")
                            .foregroundStyle(ForestTheme.muted)
                    } else {
                        Text(rootURL == nil ? "Choose a folder or drive to start." : "Volume capacity unavailable")
                            .foregroundStyle(ForestTheme.muted)
                    }
                }
                ForestMeter(fraction: volume?.fraction)
                HStack(spacing: 10) {
                    stat("Items", value: ((root?.fileCount ?? 0) + (root?.folderCount ?? 0)).formatted(), icon: "folder")
                    stat("Used Space", value: used, icon: "doc")
                    stat("Free Space", value: free, icon: "internaldrive")
                    stat("Usage", value: usage, icon: "gauge.with.dots.needle.50percent", color: ForestTheme.lime)
                }
            }
        }
        .padding(.horizontal, 24)
        .padding(.vertical, 21)
        .background(alignment: .topTrailing) {
            DiskUsageSummaryWave()
                .frame(maxWidth: 400)
                .frame(height: 74)
                .accessibilityHidden(true)
        }
        .forestCard()
        .task(id: CapacityRequest(root: rootURL, isScanning: isScanning)) {
            guard let rootURL else {
                self.volume = nil
                return
            }
            let updated = await Task.detached(priority: .utility) { Volume(root: rootURL) }.value
            if !Task.isCancelled { self.volume = updated }
        }
    }

    private struct CapacityRequest: Equatable {
        let root: URL?
        let isScanning: Bool
    }

    private func stat(_ title: String, value: String, icon: String, color: Color = ForestTheme.text) -> some View {
        HStack(spacing: 8) {
            Image(systemName: icon)
                .font(ForestTheme.heading)
                .foregroundStyle(color)
                .frame(width: 35, height: 39)
                .background(ForestTheme.tile, in: ForestTheme.controlShape)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 3) {
                Text(value).font(ForestTheme.value)
                Text(title).font(ForestTheme.caption).foregroundStyle(ForestTheme.muted)
            }
            .lineLimit(1)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .combine)
    }
}
