import AppKit
import SwiftUI

enum ForestTheme {
    static let window = Color(hex: 0x081519)
    static let sidebar = Color(hex: 0x061c1e)
    static let surface = Color(hex: 0x102a2d)
    static let surfaceEnd = Color(hex: 0x0a1c20)
    static let control = Color(hex: 0x192f34)
    static let tile = Color(hex: 0x173437)
    static let border = Color(hex: 0x315458)
    static let text = Color(hex: 0xf2f8f7)
    static let muted = Color(hex: 0xb6cdcd)
    static let track = Color(hex: 0x25494b)
    static let row = Color(hex: 0x0d2226)
    static let alternateRow = Color(hex: 0x142d32)
    static let selectedRow = Color(hex: 0x22614a)
    static let lime = Color(hex: 0xaaff6e)
    static let green = Color(hex: 0x43d94c)
    static let selectedTop = Color(hex: 0x406b31)
    static let selectedBottom = Color(hex: 0x146b36)
    static let amber = Color(hex: 0xffcb62)
    static let danger = Color(hex: 0xff746c)

    static let cardRadius: CGFloat = 16
    static let controlRadius: CGFloat = 10
    static let controlHeight: CGFloat = 34
    static let pageInset: CGFloat = 20
    static let sidebarWidth: CGFloat = 220
    static let title = Font.system(size: 28, weight: .bold)
    static let brand = Font.system(size: 22, weight: .semibold)
    static let heading = Font.system(size: 18, weight: .semibold)
    static let value = Font.system(size: 15, weight: .semibold).monospacedDigit()
    static let tableFontSize: CGFloat = 12
    static let body = Font.system(size: 13)
    static let caption = Font.system(size: 11)

    static let gloss = LinearGradient(colors: [lime, green], startPoint: .leading, endPoint: .trailing)
    static let panel = LinearGradient(colors: [surface, surfaceEnd], startPoint: .topLeading, endPoint: .bottomTrailing)

    static var cardShape: RoundedRectangle { RoundedRectangle(cornerRadius: cardRadius, style: .continuous) }
    static var controlShape: RoundedRectangle { RoundedRectangle(cornerRadius: controlRadius, style: .continuous) }
}

enum ToolkitViewMode: String, CaseIterable, Identifiable {
    case basic, advanced
    var id: Self { self }
    var title: String { rawValue.capitalized }
}

struct ToolkitPageHeader: View {
    let title: String
    let subtitle: String
    @Binding var mode: ToolkitViewMode

    var body: some View {
        HStack(alignment: .top) {
            VStack(alignment: .leading, spacing: 4) {
                Text(title).font(ForestTheme.title).accessibilityAddTraits(.isHeader)
                Text(subtitle).foregroundStyle(ForestTheme.muted)
            }
            Spacer()
            ForestSegmentedControl("View", selection: $mode, options: ToolkitViewMode.allCases) { $0.title }
        }
    }
}

private extension Color {
    init(hex: UInt32) {
        self.init(
            red: Double((hex >> 16) & 255) / 255,
            green: Double((hex >> 8) & 255) / 255,
            blue: Double(hex & 255) / 255
        )
    }
}

extension View {
    func forestAppearance() -> some View {
        self
            .font(ForestTheme.body)
            .foregroundStyle(ForestTheme.text)
            .tint(ForestTheme.lime)
            .preferredColorScheme(.dark)
    }

    func forestCard() -> some View {
        self
            .background(ForestTheme.panel, in: ForestTheme.cardShape)
            .clipShape(ForestTheme.cardShape)
            .overlay {
                ForestTheme.cardShape.strokeBorder(ForestTheme.border.opacity(0.8))
                    .allowsHitTesting(false)
            }
    }

    func forestModuleCard() -> some View {
        frame(maxWidth: .infinity, maxHeight: .infinity)
            .scrollContentBackground(.hidden)
            .forestCard()
    }

    func forestControl() -> some View {
        padding(.horizontal, 10)
            .frame(minHeight: ForestTheme.controlHeight)
            .background(ForestTheme.control, in: ForestTheme.controlShape)
            .overlay {
                ForestTheme.controlShape.strokeBorder(ForestTheme.border).allowsHitTesting(false)
            }
    }

    func forestWarning() -> some View {
        foregroundStyle(ForestTheme.amber)
            .padding(.horizontal, 12)
            .padding(.vertical, 8)
            .background(ForestTheme.amber.opacity(0.10), in: ForestTheme.controlShape)
            .overlay {
                ForestTheme.controlShape.strokeBorder(ForestTheme.amber.opacity(0.28)).allowsHitTesting(false)
            }
    }
}

struct ForestActionStyle: ButtonStyle {
    var prominent = false
    @Environment(\.isEnabled) private var isEnabled

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .fontWeight(prominent ? .semibold : .regular)
            .foregroundStyle(prominent ? ForestTheme.window : ForestTheme.text)
            .padding(.horizontal, prominent ? 16 : 10)
            .frame(minHeight: ForestTheme.controlHeight)
            .background {
                if prominent {
                    ForestTheme.controlShape.fill(ForestTheme.gloss)
                } else {
                    ForestTheme.controlShape.fill(ForestTheme.control)
                }
            }
            .overlay {
                ForestTheme.controlShape.strokeBorder(prominent ? ForestTheme.lime.opacity(0.7) : ForestTheme.border)
            }
            .opacity(isEnabled ? (configuration.isPressed ? 0.78 : 1) : 0.45)
    }
}

struct ForestMeter: View {
    let fraction: Double?

    var body: some View {
        GeometryReader { geometry in
            Capsule().fill(ForestTheme.track)
                .overlay(alignment: .leading) {
                    Capsule().fill(ForestTheme.gloss)
                        .frame(width: geometry.size.width * min(max(fraction ?? 0, 0), 1))
                }
        }
        .frame(height: 10)
        .accessibilityHidden(true)
    }
}

struct ForestSegmentedControl<Option: Hashable>: View {
    let label: String
    @Binding var selection: Option
    let options: [Option]
    let title: (Option) -> String

    init(_ label: String, selection: Binding<Option>, options: [Option], title: @escaping (Option) -> String) {
        self.label = label
        self._selection = selection
        self.options = options
        self.title = title
    }

    var body: some View {
        HStack(spacing: 8) {
            Text(label).foregroundStyle(ForestTheme.muted)
            HStack(spacing: 2) {
                ForEach(options, id: \.self) { option in
                    let selected = option == selection
                    Button {
                        selection = option
                    } label: {
                        Text(title(option))
                            .fontWeight(selected ? .semibold : .regular)
                            .foregroundStyle(selected ? ForestTheme.window : ForestTheme.text)
                            .padding(.horizontal, 10)
                            .frame(height: 24)
                            .background {
                                if selected { ForestTheme.controlShape.fill(ForestTheme.gloss) }
                            }
                            .contentShape(ForestTheme.controlShape)
                    }
                    .buttonStyle(.plain)
                    .accessibilityAddTraits(selected ? .isSelected : [])
                }
            }
            .padding(2)
            .background(ForestTheme.control, in: ForestTheme.controlShape)
            .overlay { ForestTheme.controlShape.strokeBorder(ForestTheme.border).allowsHitTesting(false) }
        }
        .fixedSize()
        .accessibilityElement(children: .contain)
        .accessibilityLabel(label)
    }
}
