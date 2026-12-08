import Foundation
import PDFKit
import Testing
@testable import ForestRoute

@Test func reportHTMLIncludesSectionsAndEscapesScanPaths() throws {
    let report = try reportFixture()
    let html = ScanReportHTML.render(report)

    for section in ["Summary", "Top Folders at Scan Root", "Top 25 Files", "File Types",
                    "Leftovers Summary", "Compare Deltas", "Top 25 Folder Deltas"] {
        #expect(html.contains("<h2>\(section)</h2>"))
    }
    #expect(html.contains("<style>"))
    #expect(!html.contains("<script>"))
    #expect(html.contains("&lt;script&gt;&amp;&quot;&#39;"))
    #expect(html.contains("1.2.012"))
    #expect(html.contains("2026-01-01T00:00:00Z"))
    #expect(html.contains("1.250 s"))
    #expect(html.contains("<td>Files added</td><td>30</td>"))
    #expect(html.contains("<td>Estimated allocated size</td><td>240 B</td>"))
    #expect(report.folders.map(\.name) == ["Largest & <Folder>", "Small"])
    #expect(report.files.map(\.allocatedSize) == (6...30).reversed().map(Int64.init))
    #expect(!html.contains("/file-5.txt"))
}

@Test func reportHTMLOmitsUnavailableOptionalSections() throws {
    let scan = ScanSummary(root: DiskNode(url: URL(fileURLWithPath: "/empty"), isDirectory: true), skippedCount: 0)
    let html = try ScanReportHTML.render(ScanReport(scan: scan, version: "1.2.012"))

    #expect(html.contains("<td>Scan time</td><td>Unavailable</td>"))
    #expect(html.contains("<h2>Top 25 Files</h2><p>No entries.</p>"))
    #expect(!html.contains("Leftovers Summary"))
    #expect(!html.contains("Compare Deltas"))
}

@Test func reportPDFContainsFirstAndLastSections() throws {
    let report = try reportFixture()
    let url = URL(fileURLWithPath: "/tmp/ForestRoute-report-\(UUID().uuidString).pdf")
    try ScanReportPDF.write(ScanReportHTML.render(report), to: url)

    let document = try #require(PDFDocument(url: url))
    #expect(document.pageCount > 1)
    let content = try #require(document.string)
    #expect(content.contains("ForestRoute Scan Report"))
    #expect(content.contains("Top 25 Files"))
    #expect(content.contains("Compare Deltas"))
    #expect(content.contains("New Large Files"))
    print("Report PDF smoke output: \(url.path)")
}

private func reportFixture() throws -> ScanReport {
    let rootURL = URL(fileURLWithPath: "/report <script>&\"'", isDirectory: true)
    let folderURL = rootURL.appending(path: "Largest & <Folder>", directoryHint: .isDirectory)
    let files = (1...30).map { index in
        DiskNode(url: folderURL.appending(path: "file-\(index).txt"), isDirectory: false,
                 logicalSize: Int64(index), allocatedSize: Int64(index))
    }
    let folder = DiskNode(url: folderURL, isDirectory: true, children: files)
    let small = DiskNode(url: rootURL.appending(path: "Small"), isDirectory: true)
    let root = DiskNode(url: rootURL, isDirectory: true, children: [small, folder])
    let date = Date(timeIntervalSince1970: 1_767_225_600)
    let scan = ScanSummary(root: root, skippedCount: 0,
                           snapshot: ScanSnapshot(date: date, exclusions: .init(), elapsedSeconds: 1.25))
    let before = DiskNode(url: rootURL, isDirectory: true, children: [small])
    let diff = try ScanDiff.compare(before: before, after: root)
    let item = LeftoverCandidate(url: URL(fileURLWithPath: "/old.cache"), name: "old.cache",
                                 kind: .caches, domain: .user)
    let group = LeftoverGroup(id: "old", displayName: "Old App", guessedBundleID: nil, vendor: nil,
                              confidence: .medium, reasons: [], members: [item])
    let leftovers = LeftoverScanResult(
        groups: [SizedLeftoverGroup(group: group, members: [
            SizedLeftover(candidate: item, bytes: 240, sizeIsIncomplete: true),
        ])], skippedLocations: [])
    let comparison = ScanReport.Comparison(baselineDate: date.addingTimeInterval(-60),
                                           diff: diff, skippedFolders: false)
    return try ScanReport(scan: scan, version: "1.2.012", leftovers: leftovers, comparison: comparison)
}
