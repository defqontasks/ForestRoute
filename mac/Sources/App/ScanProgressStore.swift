import Combine

@MainActor
final class ScanProgressStore: ObservableObject {
    @Published var latest: ScanProgress?
}
