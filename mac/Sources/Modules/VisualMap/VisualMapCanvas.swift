import SwiftUI

struct VisualMapCanvas: View {
    let layout: VisualMapLayout
    let colouring: VisualMapColouring
    let isScanning: Bool
    let onZoom: ([UUID]) -> Void
    let onTrash: (VisualMapLayout.Item, NSWindow) -> Void

    private struct Hover {
        let region: VisualMapLayout.Region
        let point: CGPoint
    }

    @State private var hover: Hover?

    var body: some View {
        Canvas { context, _ in
            for region in layout.regions {
                let path = drawingPath(region.shape)
                context.fill(path, with: .color(colouring.color(for: region)))
                context.stroke(path, with: .color(.primary.opacity(0.35)), lineWidth: 0.75)
                if case let .rectangle(rect) = region.shape, rect.width >= 36, rect.height >= 18 {
                    var clipped = context
                    clipped.clip(to: Path(rect.insetBy(dx: 3, dy: 0)))
                    clipped.draw(
                        Text(region.item.name).font(.caption).foregroundColor(.primary),
                        at: CGPoint(x: rect.minX + 4, y: rect.minY + 9), anchor: .leading
                    )
                }
            }
            if let hover {
                context.stroke(drawingPath(hover.region.shape), with: .color(.primary), lineWidth: 1.5)
            }
        }
        .accessibilityLabel("Disk usage map")
        .overlay {
            VisualMapPointer(layout: layout, isScanning: isScanning, onZoom: onZoom, onTrash: onTrash) { region, point in
                guard let region else { hover = nil; return }
                if hover?.region.item.path != region.item.path || hover?.region.item.name != region.item.name {
                    hover = Hover(region: region, point: point)
                }
            }
        }
        .overlay {
            if let hover {
                GeometryReader { geometry in
                    tooltip(hover, size: geometry.size)
                }
                .allowsHitTesting(false)
            }
        }
    }

    private func tooltip(_ hover: Hover, size: CGSize) -> some View {
        let item = hover.region.item
        let path = (item.node?.url ?? item.aggregateFolderURL)?.path ?? ""
        let width = min(360, size.width)
        let x = min(max(0, hover.point.x - width / 2), size.width - width)
        let showBelow = hover.point.y < size.height / 2
        let y = showBelow ? hover.point.y + 14 : hover.point.y - size.height - 14
        return VStack(alignment: .leading, spacing: 3) {
            if item.node == nil {
                Text(item.name).fontWeight(.semibold)
            }
            Text(path).fixedSize(horizontal: false, vertical: true)
            Text(ByteFormatting.string(for: item.bytes)).monospacedDigit()
        }
        .font(.caption)
        .padding(8)
        .frame(width: width, alignment: .leading)
        .background(ForestTheme.control, in: ForestTheme.controlShape)
        .overlay(ForestTheme.controlShape.strokeBorder(ForestTheme.border))
        .shadow(radius: 3)
        .frame(width: size.width, height: size.height, alignment: showBelow ? .topLeading : .bottomLeading)
        .offset(x: x, y: y)
    }

    private func drawingPath(_ shape: VisualMapLayout.Shape) -> Path {
        switch shape {
        case .rectangle(let rect):
            return Path(rect)
        case .sector(let center, let radii, let angles):
            let start = Angle.radians(angles.lowerBound - .pi / 2)
            let end = Angle.radians(angles.upperBound - .pi / 2)
            let inner = radii.lowerBound
            let outer = radii.upperBound
            var path = Path()
            // Two half arcs also cover the case of a single item spanning the whole circle.
            let middle = Angle.radians((start.radians + end.radians) / 2)
            path.addArc(center: center, radius: outer, startAngle: start, endAngle: middle, clockwise: false)
            path.addArc(center: center, radius: outer, startAngle: middle, endAngle: end, clockwise: false)
            if inner > 0 {
                path.addLine(to: CGPoint(x: center.x + inner * cos(end.radians),
                                         y: center.y + inner * sin(end.radians)))
                path.addArc(center: center, radius: inner, startAngle: end, endAngle: middle, clockwise: true)
                path.addArc(center: center, radius: inner, startAngle: middle, endAngle: start, clockwise: true)
            } else {
                path.addLine(to: center)
            }
            path.closeSubpath()
            return path
        }
    }
}
