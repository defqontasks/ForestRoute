import SwiftUI

struct DiskUsageSummaryWave: View {
    var body: some View {
        Canvas { context, size in
            let w = size.width
            let h = size.height
            var wave = Path()
            wave.move(to: CGPoint(x: 0, y: h))
            wave.addQuadCurve(to: CGPoint(x: w * 0.49, y: h * 0.65),
                              control: CGPoint(x: w * 0.25, y: h * 0.05))
            wave.addCurve(to: CGPoint(x: w, y: 0), control1: CGPoint(x: w * 0.66, y: h),
                          control2: CGPoint(x: w * 0.78, y: h * 0.2))
            wave.addLine(to: CGPoint(x: w, y: h * 0.40))
            wave.addCurve(to: CGPoint(x: w * 0.49, y: h * 0.87),
                          control1: CGPoint(x: w * 0.80, y: h * 0.35), control2: CGPoint(x: w * 0.69, y: h * 1.20))
            wave.addQuadCurve(to: CGPoint(x: 0, y: h), control: CGPoint(x: w * 0.21, y: h * 0.42))
            wave.closeSubpath()
            context.fill(wave, with: .linearGradient(
                Gradient(colors: [.clear, ForestTheme.green.opacity(0.20), ForestTheme.lime.opacity(0.33),
                                  ForestTheme.green.opacity(0.12)]),
                startPoint: .zero, endPoint: CGPoint(x: w, y: h * 0.60)
            ))
        }
        .allowsHitTesting(false)
    }
}
