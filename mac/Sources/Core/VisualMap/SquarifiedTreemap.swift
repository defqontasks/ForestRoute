import Foundation

enum SquarifiedTreemap {
    /// Returns one rectangle per positive weight, in descending weight order.
    static func layout(weights: [Double], in bounds: CGRect) -> [CGRect] {
        guard let smallest = weights.last, smallest > 0,
              bounds.width > 0, bounds.height > 0 else { return [] }
        let scale = bounds.width * bounds.height / weights.reduce(0, +)
        var remaining = bounds
        var remainingArea = bounds.width * bounds.height
        var rects: [CGRect] = []
        var start = 0

        while start < weights.count {
            let side = min(remaining.width, remaining.height)
            guard side > 0 else { break }
            let maxArea = weights[start] * scale
            var end = start + 1
            var area = maxArea
            var ratio = worstRatio(area: area, smallest: area, largest: area, side: side)
            while end < weights.count {
                let next = weights[end] * scale
                let candidate = worstRatio(area: area + next, smallest: next, largest: maxArea, side: side)
                guard candidate <= ratio else { break }
                ratio = candidate
                area += next
                end += 1
            }

            // Lay each row along the short side and consume space along the long side.
            let vertical = remaining.width >= remaining.height
            let longSide = vertical ? remaining.width : remaining.height
            let thickness = end == weights.count ? longSide : min(longSide, longSide * area / remainingArea)
            var offset: CGFloat = 0
            for index in start..<end {
                let length = index == end - 1 ? side - offset : min(side - offset, side * weights[index] * scale / area)
                rects.append(vertical
                    ? CGRect(x: remaining.minX, y: remaining.minY + offset, width: thickness, height: length)
                    : CGRect(x: remaining.minX + offset, y: remaining.minY, width: length, height: thickness))
                offset += length
            }
            remaining = vertical
                ? CGRect(x: remaining.minX + thickness, y: remaining.minY,
                         width: longSide - thickness, height: side)
                : CGRect(x: remaining.minX, y: remaining.minY + thickness,
                         width: side, height: longSide - thickness)
            remainingArea = remaining.width * remaining.height
            start = end
        }
        return rects
    }

    private static func worstRatio(area: Double, smallest: Double, largest: Double, side: Double) -> Double {
        let square = pow(area / side, 2)
        return max(largest / square, square / smallest)
    }
}
