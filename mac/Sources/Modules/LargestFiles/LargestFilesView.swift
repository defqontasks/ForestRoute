import SwiftUI

struct LargestFilesView: View {
    @ObservedObject var context: AppContext
    @ObservedObject var results: ScanResultsStore

    @State private var limit = 100
    @State private var filter = ""
    @State private var sortOrder = [KeyPathComparator(\LargestFile.allocatedSize, order: .reverse)]
    @State private var selection: UUID?
    @State private var ranking: Ranking?

    private struct Request: Equatable {
        let scanID: UUID?
        let limit: Int
        let filter: String
    }

    private struct Ranking {
        let request: Request
        let files: [LargestFile]
    }

    var body: some View {
        let summary = results.summary
        let request = Request(
            scanID: summary?.id, limit: limit,
            filter: filter.trimmingCharacters(in: .whitespacesAndNewlines)
        )

        VStack(spacing: 0) {
            HStack {
                TextField("Filter by name or path", text: $filter)
                    .textFieldStyle(.roundedBorder)
                Picker("Top", selection: $limit) {
                    ForEach([50, 100, 500, 1000], id: \.self) { Text($0, format: .number).tag($0) }
                }
                .fixedSize()
            }
            .padding()
            Divider()

            if summary == nil {
                if context.isScanning {
                    ContentUnavailableView("Scanning…", systemImage: "magnifyingglass")
                } else {
                    ContentUnavailableView {
                        Label("No Scan Results", systemImage: "doc.text.magnifyingglass")
                    } description: {
                        Text("Start a scan in Disk Usage to see the largest files here.")
                    }
                }
            } else if let ranking, ranking.request == request {
                if ranking.files.isEmpty {
                    ContentUnavailableView(
                        request.filter.isEmpty ? "No Files" : "No Matching Files",
                        systemImage: "doc.text.magnifyingglass"
                    )
                } else {
                    table(ranking.files.sorted(using: sortOrder), request: request)
                }
            } else {
                ProgressView("Ranking files…")
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .forestModuleCard()
        .task(id: request) {
            await rank(summary, request: request)
        }
    }

    private func table(_ files: [LargestFile], request: Request) -> some View {
        Table(files, selection: $selection, sortOrder: $sortOrder) {
            TableColumn("Name", value: \.name) { file in
                Text(file.name).lineLimit(1).help(file.name)
            }
            .width(min: 90, ideal: 150)
            TableColumn("Size on Disk", value: \.allocatedSize) { file in
                Text(ByteFormatting.string(for: file.allocatedSize))
                    .monospacedDigit()
                    .help("Logical size: \(ByteFormatting.string(for: file.node.logicalSize))")
            }
            .width(min: 65, ideal: 82)
            TableColumn("Extension", value: \.fileExtension) { file in
                Text(file.fileExtension.isEmpty ? "—" : file.fileExtension)
                    .lineLimit(1)
            }
            .width(min: 58, ideal: 72)
            TableColumn("Modified", sortUsing: KeyPathComparator(\LargestFile.modifiedDate)) { file in
                if let date = file.modifiedDate {
                    Text(date, format: .dateTime.year().month().day())
                        .lineLimit(1)
                        .help(date.formatted(date: .abbreviated, time: .standard))
                } else {
                    Text("—")
                }
            }
            .width(min: 78, ideal: 105)
            TableColumn("Path", value: \.path) { file in
                Text(file.path).lineLimit(1).truncationMode(.middle).help(file.path)
            }
            .width(min: 95, ideal: 165)
            TableColumn("Delete Risk", value: \.riskLevel) { file in
                Text(file.riskLevel.title).help(file.risk.reason)
            }
            .width(min: 70, ideal: 85)
        }
        .modifier(ScanFileActions(files: files, scanID: request.scanID, context: context))
    }

    private func rank(_ summary: ScanSummary?, request: Request) async {
        guard !Task.isCancelled else { return }
        selection = nil
        ranking = nil
        guard let summary else { return }
        do {
            if !request.filter.isEmpty {
                try await Task.sleep(for: .milliseconds(150))
            }
            let worker = Task.detached(priority: .userInitiated) {
                try LargestFiles.ranked(
                    in: summary.root, limit: request.limit, filter: request.filter,
                    riskContext: LocalDeleteRisk.context
                )
            }
            let files = try await withTaskCancellationHandler {
                try await worker.value
            } onCancel: {
                worker.cancel()
            }
            try Task.checkCancellation()
            ranking = Ranking(request: request, files: files)
        } catch is CancellationError {
            return
        } catch {
            assertionFailure("Unexpected ranking error: \(error)")
        }
    }
}
