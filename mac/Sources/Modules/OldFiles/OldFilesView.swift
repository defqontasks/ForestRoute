import SwiftUI

struct OldFilesView: View {
    @ObservedObject var context: AppContext
    @ObservedObject var results: ScanResultsStore

    @AppStorage("oldFiles.minimumMB") private var minimumMB = OldFileCriteria.defaultMinimumMB
    @AppStorage("oldFiles.months") private var months = OldFileCriteria.defaultMonths
    @State private var selection: UUID?
    @State private var search: Search?

    private struct Request: Equatable {
        let scanID: UUID?
        let minimumMB: Int
        let months: Int
    }

    private struct Search {
        let request: Request
        let files: [OldFile]?
    }

    var body: some View {
        let summary = results.summary
        let request = Request(scanID: summary?.id, minimumMB: minimumMB, months: months)

        VStack(spacing: 0) {
            HStack(spacing: 16) {
                HStack(spacing: 6) {
                    Text("Minimum Size (MB)")
                    TextField("Minimum Size (MB)", value: $minimumMB, format: .number.grouping(.never))
                        .frame(width: 84)
                }
                HStack(spacing: 6) {
                    Text("Unused for More Than (Months)")
                    TextField("Unused for More Than (Months)", value: $months, format: .number.grouping(.never))
                        .frame(width: 64)
                }
            }
            .textFieldStyle(.roundedBorder)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding()
            Divider()

            if summary == nil {
                if context.isScanning {
                    ContentUnavailableView("Scanning…", systemImage: "magnifyingglass")
                } else {
                    ContentUnavailableView(
                        "No Scan Results", systemImage: "clock.arrow.circlepath",
                        description: Text("Start a scan in Disk Usage to find old files.")
                    )
                }
            } else if let search, search.request == request {
                if let files = search.files {
                    if files.isEmpty {
                        ContentUnavailableView("No Matching Files", systemImage: "clock.arrow.circlepath")
                    } else {
                        table(files, request: request)
                    }
                } else {
                    ContentUnavailableView(
                        "Invalid Filters", systemImage: "exclamationmark.circle",
                        description: Text("Enter a positive size in MB and a valid number of months.")
                    )
                }
            } else {
                ProgressView("Checking last-used dates…")
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .forestModuleCard()
        .task(id: request) {
            await find(in: summary, request: request)
        }
    }

    private func table(_ files: [OldFile], request: Request) -> some View {
        Table(files, selection: $selection) {
            TableColumn("Size") { file in
                Text(ByteFormatting.string(for: file.size)).monospacedDigit()
            }
            .width(min: 65, ideal: 82)
            TableColumn("Last Used") { file in
                Text(file.lastUse.date, format: .dateTime.year().month().day())
                    .lineLimit(1)
                    .help(file.lastUse.date.formatted(date: .abbreviated, time: .standard))
            }
            .width(min: 80, ideal: 105)
            TableColumn("Source") { file in
                Text(file.lastUse.source.rawValue).lineLimit(1)
            }
            .width(min: 80, ideal: 105)
            TableColumn("Path") { file in
                Text(file.url.path).lineLimit(1).truncationMode(.middle).help(file.url.path)
            }
            .width(min: 100, ideal: 240)
            TableColumn("Delete Risk") { file in
                Text(file.risk.level.title).help(file.risk.reason)
            }
            .width(min: 70, ideal: 85)
        }
        .modifier(ScanFileActions(files: files, scanID: request.scanID, context: context))
    }

    private func find(in summary: ScanSummary?, request: Request) async {
        guard !Task.isCancelled else { return }
        selection = nil
        guard let summary else { return }
        guard let criteria = OldFileCriteria(
            minimumMB: request.minimumMB, months: request.months, now: .now, calendar: .current
        ) else {
            search = Search(request: request, files: nil)
            return
        }

        let worker = Task.detached(priority: .userInitiated) {
            try OldFiles.find(in: summary.root, criteria: criteria) {
                LocalDeleteRisk.current(for: $0, isDirectory: false)
            }
        }
        do {
            let files = try await withTaskCancellationHandler {
                try await worker.value
            } onCancel: {
                worker.cancel()
            }
            try Task.checkCancellation()
            search = Search(request: request, files: files)
        } catch is CancellationError {
            return
        } catch {
            assertionFailure("Unexpected Old Files lookup error: \(error)")
        }
    }
}
