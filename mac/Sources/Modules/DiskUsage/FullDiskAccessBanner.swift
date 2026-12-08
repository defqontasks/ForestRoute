import AppKit
import SwiftUI

struct FullDiskAccessBanner: View {
    var permissionDenied = false
    var checksAccessOnFocus = true
    var skippedCount = 0

    @AppStorage("dismissedFullDiskAccessBanner") private var dismissed = false
    @Environment(\.controlActiveState) private var windowState
    @State private var access = FullDiskAccess.unknown

    var body: some View {
        Group {
            let showsHelp = (permissionDenied || access == .likelyMissing) && !dismissed
            if skippedCount > 0 || showsHelp {
                HStack(spacing: 10) {
                    if skippedCount > 0 {
                        Label(skippedCount == 1
                              ? "1 folder was skipped due to macOS permissions."
                              : "\(skippedCount) folders were skipped due to macOS permissions.",
                              systemImage: "exclamationmark.triangle")
                    } else {
                        Label("Full Disk Access lets ForestRoute scan protected folders.", systemImage: "lock")
                    }
                    Spacer(minLength: 0)
                    if showsHelp {
                        Button("Open Settings") {
                            if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_AllFiles") {
                                NSWorkspace.shared.open(url)
                            }
                        }
                        .help("Full Disk Access lets ForestRoute scan protected folders.")
                        Button {
                            dismissed = true
                        } label: {
                            Image(systemName: "xmark")
                        }
                        .accessibilityLabel("Dismiss Full Disk Access notice")
                    }
                }
                .font(ForestTheme.caption)
                .forestWarning()
            }
        }
        .task(id: windowState) {
            guard checksAccessOnFocus, !dismissed, windowState != .inactive else { return }
            let detected = await Task.detached(priority: .utility) { FullDiskAccess.detect() }.value
            if !Task.isCancelled { access = detected }
        }
    }
}
