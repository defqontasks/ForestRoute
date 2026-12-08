import Charts
import SwiftUI

struct FileTypeCharts: View {
    let breakdown: FileTypeBreakdown

    var body: some View {
        HStack(alignment: .top, spacing: 20) {
            VStack(alignment: .leading, spacing: 6) {
                Text("Size on Disk by Category").font(.headline)
                Chart(breakdown.categories.filter { $0.allocatedSize > 0 }) { row in
                    SectorMark(
                        angle: .value("Size on Disk", row.allocatedSize),
                        innerRadius: .ratio(0.6)
                    )
                    .foregroundStyle(by: .value("Category", row.categoryName))
                }
                .chartLegend(position: .bottom)
                .accessibilityLabel("Size on disk by category")
            }
            .frame(maxWidth: .infinity)

            VStack(alignment: .leading, spacing: 6) {
                Text("Top 15 Extensions by Size on Disk").font(.headline)
                Chart(breakdown.topExtensions) { row in
                    BarMark(
                        x: .value("Size on Disk", row.allocatedSize),
                        y: .value("Extension", row.name)
                    )
                    .accessibilityValue(ByteFormatting.string(for: row.allocatedSize))
                }
                .chartYScale(domain: breakdown.topExtensions.map(\.name))
                .chartXAxis {
                    AxisMarks(values: .automatic(desiredCount: 4)) { value in
                        AxisGridLine()
                        AxisValueLabel {
                            if let bytes = value.as(Int64.self) {
                                Text(ByteFormatting.string(for: bytes))
                            }
                        }
                    }
                }
                .accessibilityLabel("Top extensions by size on disk")
            }
            .frame(maxWidth: .infinity)
        }
        .frame(height: 192)
        .padding(.horizontal)
        .padding(.vertical, 8)
    }
}
