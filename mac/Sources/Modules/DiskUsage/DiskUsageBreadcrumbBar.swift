import SwiftUI

struct DiskUsageBreadcrumbBar: View {
    let crumbs: [DiskBreadcrumb]
    let navigate: (DiskBreadcrumb) -> Void

    var body: some View {
        ScrollView(.horizontal) {
            HStack(spacing: 5) {
                ForEach(crumbs) { crumb in
                    if crumb.id != crumbs.first?.id {
                        Image(systemName: "chevron.right")
                            .foregroundStyle(.secondary)
                            .accessibilityHidden(true)
                    }
                    Button(crumb.title) { navigate(crumb) }
                        .buttonStyle(.link)
                }
            }
            .font(.caption)
        }
        .defaultScrollAnchor(.trailing)
        .scrollIndicators(.hidden)
        .accessibilityLabel("Folder path")
    }
}
