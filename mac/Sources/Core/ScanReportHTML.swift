import Foundation

enum ScanReportHTML {
    private static let locale = Locale(identifier: "en_US_POSIX")

    static func render(_ report: ScanReport) -> String {
        let scan = report.scan
        let root = scan.root
        let summary = [
            ["Root", root.url.path],
            ["Scan date", scan.snapshot.map { $0.date.ISO8601Format() } ?? "Unavailable"],
            ["Scan time", scan.snapshot?.elapsedSeconds.map { String(format: "%.3f s", locale: locale, $0) }
                ?? "Unavailable"],
            ["Allocated size", size(root.allocatedSize)],
            ["Logical size", size(root.logicalSize)],
            ["Files", String(root.fileCount)],
            ["Folders", String(root.folderCount)],
            ["Skipped folders", String(scan.skippedCount)],
            ["ForestRoute version", report.version],
        ]
        func itemRow(_ node: DiskNode) -> [String] {
            [node.url.path, size(node.allocatedSize), size(node.logicalSize)]
        }

        return """
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8" />
        <meta name="viewport" content="width=device-width, initial-scale=1" />
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'" />
        <title>ForestRoute Scan Report</title>
        <style>
          body { max-width: 68rem; margin: 2rem auto; padding: 0 1.5rem; color: #17232d;
                 background: white; font: 14px/1.45 system-ui, sans-serif; }
          h1 { color: #164536; border-bottom: 2px solid #164536; padding-bottom: .4rem; }
          h2 { margin: 1.5rem 0 .4rem; break-after: avoid; }
          table { width: 100%; border-collapse: collapse; }
          th, td { padding: .32rem .5rem; border-bottom: 1px solid #ced9d4; text-align: left;
                   vertical-align: top; overflow-wrap: anywhere; }
          th { color: #164536; background: #eef5f1; }
          tr { break-inside: avoid; }
          @media print { body { margin: 0; padding: 0; } }
        </style>
        </head>
        <body>
        <h1>ForestRoute Scan Report</h1>
        \(table("Summary", ["Metric", "Value"], summary))
        \(table("Top Folders at Scan Root", ["Path", "Allocated Size", "Logical Size"], report.folders.map(itemRow)))
        \(table("Top 25 Files", ["Path", "Allocated Size", "Logical Size"], report.files.map(itemRow)))
        \(table("File Types", ["Category", "Files", "Allocated Size"],
                report.fileTypes.map { [$0.name, String($0.fileCount), size($0.allocatedSize)] }))
        \(report.leftovers.map(leftoversSection) ?? "")
        \(report.comparison.map(compareSection) ?? "")
        </body>
        </html>
        """
    }

    private static func leftoversSection(_ result: LeftoverScanResult) -> String {
        let members = result.groups.flatMap(\.members)
        return table("Leftovers Summary", ["Metric", "Value"], [
            ["Scope", "Latest Leftovers scan"],
            ["Groups", String(result.groups.count)],
            ["Items", String(members.count)],
            ["Estimated allocated size", size(members.reduce(0) { $0 + $1.bytes })],
            ["Items with incomplete sizes", String(members.count { $0.sizeIsIncomplete })],
            ["Skipped locations", String(result.skippedLocations.count)],
        ])
    }

    private static func compareSection(_ comparison: ScanReport.Comparison) -> String {
        let diff = comparison.diff
        return """
        \(table("Compare Deltas", ["Metric", "Value"], [
            ["Baseline scan date", comparison.baselineDate.ISO8601Format()],
            ["Baseline allocated size", size(diff.before)],
            ["Current allocated size", size(diff.after)],
            ["Allocated size change", signedSize(diff.delta)],
            ["Files added", String(diff.addedFileCount)],
            ["Files removed", String(diff.removedFileCount)],
            ["Changed folders", String(diff.folders.count)],
            ["New large files", String(diff.newLargeFiles.count)],
            ["Unreadable folders in either scan", comparison.skippedFolders ? "Yes" : "No"],
        ]))
        \(table("Top 25 Folder Deltas", ["Path", "Change", "Allocated Size Change"],
                diff.folders.prefix(ScanReport.rowLimit).map { [$0.path, $0.kind.rawValue, signedSize($0.delta)] }))
        \(table("Top 25 New Large Files", ["Path", "Allocated Size"],
                diff.newLargeFiles.prefix(ScanReport.rowLimit).map { [$0.path, size($0.size)] }))
        """
    }

    private static func table(_ title: String, _ columns: [String], _ rows: [[String]]) -> String {
        let header = columns.map { "<th scope=\"col\">\(escape($0))</th>" }.joined()
        let body = rows.map { row in
            "<tr>" + row.map { "<td>\(escape($0))</td>" }.joined() + "</tr>"
        }.joined(separator: "\n")
        return "<h2>\(escape(title))</h2>" + (rows.isEmpty ? "<p>No entries.</p>"
            : "<table><thead><tr>\(header)</tr></thead><tbody>\(body)</tbody></table>")
    }

    private static func size(_ bytes: Int64) -> String {
        SizeFormatter.string(for: bytes, locale: locale)
    }

    private static func signedSize(_ bytes: Int64) -> String {
        (bytes > 0 ? "+" : "") + size(bytes)
    }

    private static func escape(_ value: String) -> String {
        var escaped = ""
        for scalar in value.unicodeScalars {
            switch scalar {
            case "&": escaped += "&amp;"
            case "<": escaped += "&lt;"
            case ">": escaped += "&gt;"
            case "\"": escaped += "&quot;"
            case "'": escaped += "&#39;"
            default:
                switch scalar.value {
                case 0...8, 11...12, 14...31, 0xFFFE...0xFFFF:
                    escaped += "\\u{\(String(scalar.value, radix: 16))}"
                default:
                    escaped.unicodeScalars.append(scalar)
                }
            }
        }
        return escaped
    }
}
