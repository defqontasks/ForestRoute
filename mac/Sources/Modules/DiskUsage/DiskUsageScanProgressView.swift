import SwiftUI

struct DiskUsageScanProgressView: View {
    @ObservedObject var store: ScanProgressStore
    let rootURL: URL?

    var body: some View {
        let progress = store.latest
        let path = progress?.currentPath ?? rootURL?.path ?? ""
        let size = SizeFormatter.string(for: progress?.bytesFound ?? 0)
        let items = (progress?.itemsScanned ?? 0).formatted()

        VStack(alignment: .leading, spacing: 4) {
            ProgressView {
                Text("\(items) items scanned · \(size)")
                    .monospacedDigit()
            }
            .progressViewStyle(.linear)
            Text(path)
                .font(.caption)
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .truncationMode(.middle)
                .help(path)
                .accessibilityLabel("Current folder")
                .accessibilityValue(path)
        }
    }
}
