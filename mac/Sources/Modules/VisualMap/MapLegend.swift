import SwiftUI

enum VisualMapColouring {
    case category, depth

    func color(for region: VisualMapLayout.Region) -> Color {
        guard region.item.node != nil else { return .gray.opacity(0.5) }
        switch self {
        case .category: return Self.categoryColor(region.item.category)
        case .depth: return Self.depthColor(region.depth)
        }
    }

    static func categoryColor(_ category: FileTypeCategory?) -> Color {
        switch category {
        case .images: .purple
        case .video: .pink
        case .audio: .indigo
        case .documents: .blue
        case .archives: .orange
        case .code: .green
        case .apps: .teal
        case .diskImages: .brown
        case .other: .gray
        case nil: .secondary.opacity(0.55)
        }
    }

    private static let depthColors: [Color] = [.blue, .teal, .purple]

    static func depthColor(_ depth: Int) -> Color {
        depthColors[depth]
    }
}

struct MapLegend: View {
    let colouring: VisualMapColouring

    var body: some View {
        ScrollView(.horizontal) {
            HStack(spacing: 12) {
                switch colouring {
                case .category:
                    ForEach(FileTypeCategory.allCases, id: \.self) { category in
                        key(category.rawValue, color: VisualMapColouring.categoryColor(category))
                    }
                    key("Folders", color: VisualMapColouring.categoryColor(nil))
                case .depth:
                    ForEach(0..<VisualMapLayout.depthLimit, id: \.self) { depth in
                        key("Level \(depth + 1)", color: VisualMapColouring.depthColor(depth))
                    }
                }
            }
            .font(.caption)
        }
    }

    private func key(_ name: String, color: Color) -> some View {
        HStack(spacing: 4) {
            RoundedRectangle(cornerRadius: 2)
                .fill(color)
                .frame(width: 10, height: 10)
                .accessibilityHidden(true)
            Text(name)
        }
    }
}
