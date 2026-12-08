import AppKit

final class DiskUsagePercentBar: NSView {
    var fraction = 0.0 {
        didSet { needsDisplay = true }
    }

    override func draw(_ dirtyRect: NSRect) {
        let radius = bounds.height / 2
        NSColor(ForestTheme.track).setFill()
        NSBezierPath(roundedRect: bounds, xRadius: radius, yRadius: radius).fill()
        guard fraction > 0 else { return }

        var fill = bounds
        fill.size.width = min(bounds.width, max(radius, bounds.width * fraction))
        let path = NSBezierPath(roundedRect: fill, xRadius: radius, yRadius: radius)
        NSGradient(starting: NSColor(ForestTheme.lime), ending: NSColor(ForestTheme.green))?.draw(in: path, angle: 0)
    }
}
