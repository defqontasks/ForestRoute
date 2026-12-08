import CoreGraphics
import CoreText
import Foundation

enum ScanReportPDF {
    static func write(_ html: String, to url: URL) throws {
        // The report builder emits well-formed HTML so the PDF can use its actual table cells and headings.
        let document = try XMLDocument(data: Data(html.utf8), options: [.nodeLoadExternalEntitiesNever])
        guard let body = document.rootElement()?.elements(forName: "body").first else {
            throw CocoaError(.fileReadCorruptFile)
        }
        let data = NSMutableData()
        guard let consumer = CGDataConsumer(data: data) else { throw CocoaError(.fileWriteUnknown) }
        var mediaBox = CGRect(x: 0, y: 0, width: 595, height: 842)
        guard let context = CGContext(consumer: consumer, mediaBox: &mediaBox, [
            kCGPDFContextTitle: "ForestRoute Scan Report",
        ] as CFDictionary) else { throw CocoaError(.fileWriteUnknown) }

        var layout = PageLayout(context: context, bounds: mediaBox)
        layout.newPage()
        for element in (body.children ?? []).compactMap({ $0 as? XMLElement }) {
            switch element.name {
            case "h1": layout.heading(element.stringValue ?? "", size: 23)
            case "h2": layout.heading(element.stringValue ?? "", size: 15)
            case "p": layout.row([element.stringValue ?? ""], widths: [layout.width])
            case "table": layout.table(element)
            default: continue
            }
        }
        context.endPDFPage()
        context.closePDF()
        try (data as Data).write(to: url, options: .atomic)
    }

    private struct PageLayout {
        let context: CGContext
        let bounds: CGRect
        private let margin: CGFloat = 36
        private let green = CGColor(red: 0.09, green: 0.27, blue: 0.21, alpha: 1)
        private let ink = CGColor(red: 0.09, green: 0.14, blue: 0.18, alpha: 1)
        private var y: CGFloat = 0
        private var page = 0

        init(context: CGContext, bounds: CGRect) {
            self.context = context
            self.bounds = bounds
        }

        var width: CGFloat { bounds.width - 2 * margin }

        mutating func newPage() {
            if page > 0 { context.endPDFPage() }
            page += 1
            context.beginPDFPage(nil)
            context.textMatrix = .identity
            y = bounds.height - margin
            let footer = CTLineCreateWithAttributedString(text("ForestRoute  •  \(page)", size: 9, bold: false))
            context.textPosition = CGPoint(x: margin, y: 19)
            CTLineDraw(footer, context)
        }

        mutating func heading(_ value: String, size: CGFloat) {
            if y - size - 60 < margin { newPage() }
            y -= 10
            row([value], widths: [width], size: size, bold: true)
        }

        mutating func table(_ element: XMLElement) {
            let labels = element.elements(forName: "thead").first?.elements(forName: "tr").first?
                .elements(forName: "th").compactMap(\.stringValue) ?? []
            let widths: [CGFloat] = labels.count == 3
                ? [width * 0.58, width * 0.20, width * 0.22]
                : [width * 0.34, width * 0.66]
            row(labels, widths: widths, bold: true)
            for entry in element.elements(forName: "tbody").first?.elements(forName: "tr") ?? [] {
                let cells = entry.elements(forName: "td").map { $0.stringValue ?? "" }
                row(cells, widths: widths, header: labels)
            }
        }

        mutating func row(_ values: [String], widths: [CGFloat], size: CGFloat = 11,
                          bold: Bool = false, header: [String] = []) {
            let padding: CGFloat = 5
            let columns = zip(values, widths).map { value, width in
                (CTFramesetterCreateWithAttributedString(text(value, size: size, bold: bold)), width)
            }
            let height = columns.reduce(size) { largest, column in
                let (framesetter, width) = column
                let constraints = CGSize(width: width - 2 * padding, height: .greatestFiniteMagnitude)
                let measured = CTFramesetterSuggestFrameSizeWithConstraints(
                    framesetter, CFRange(location: 0, length: 0), nil, constraints, nil)
                return max(largest, measured.height)
            } + 2 * padding + 2

            if y - height < margin {
                newPage()
                if !header.isEmpty { row(header, widths: widths, bold: true) }
            }

            var x = margin
            for (framesetter, width) in columns {
                let rect = CGRect(x: x + padding, y: y - height + padding,
                                  width: width - 2 * padding, height: height - 2 * padding)
                let path = CGPath(rect: rect, transform: nil)
                let frame = CTFramesetterCreateFrame(framesetter, CFRange(location: 0, length: 0), path, nil)
                CTFrameDraw(frame, context)
                x += width
            }
            y -= height
            context.setStrokeColor(CGColor(gray: 0.82, alpha: 1))
            context.setLineWidth(0.45)
            context.move(to: CGPoint(x: margin, y: y))
            context.addLine(to: CGPoint(x: margin + width, y: y))
            context.strokePath()
        }

        private func text(_ value: String, size: CGFloat, bold: Bool) -> NSAttributedString {
            let font = CTFontCreateWithName((bold ? "Helvetica-Bold" : "Helvetica") as CFString, size, nil)
            return NSAttributedString(string: value, attributes: [
                NSAttributedString.Key(kCTFontAttributeName as String): font,
                NSAttributedString.Key(kCTForegroundColorAttributeName as String): bold ? green : ink,
            ])
        }
    }
}
