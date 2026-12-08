import AppKit
import Combine
import SwiftUI

struct FullDiskAccessGateView: View {
    @ObservedObject var context: AppContext

    private let settingsURL = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_AllFiles")!

    var body: some View {
        VStack(spacing: 20) {
            Image(systemName: "lock.shield.fill")
                .font(.system(size: 48))
                .foregroundStyle(ForestTheme.lime)

            Text("Allow Full Disk Access")
                .font(ForestTheme.title)

            Text("ForestRoute needs Full Disk Access to scan and safely clean items in Library and other protected folders.")
                .multilineTextAlignment(.center)
                .foregroundStyle(ForestTheme.muted)
                .frame(maxWidth: 500)

            Button("Open Full Disk Access Settings") {
                NSWorkspace.shared.open(settingsURL)
            }
            .buttonStyle(ForestActionStyle(prominent: true))

            Text("Enable ForestRoute in System Settings, then return here. macOS may require you to relaunch the app before access is granted.")
                .font(ForestTheme.caption)
                .multilineTextAlignment(.center)
                .foregroundStyle(ForestTheme.muted)
                .frame(maxWidth: 500)
        }
        .padding(40)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(ForestTheme.window)
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            Task { await context.refreshFullDiskAccess() }
        }
        .task(id: context.fullDiskAccess) {
            while !Task.isCancelled && context.requiresFullDiskAccess {
                try? await Task.sleep(for: .seconds(3))
                guard !Task.isCancelled else { return }
                await context.refreshFullDiskAccess()
            }
        }
    }
}
