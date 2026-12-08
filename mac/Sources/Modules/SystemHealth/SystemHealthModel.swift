import Foundation

@MainActor
final class SystemHealthModel: ObservableObject {
    @Published private(set) var snapshot = SystemHealthSnapshot.empty
    @Published private(set) var cpuHistory = HealthHistory()
    @Published private(set) var memoryHistory = HealthHistory()
    @Published private(set) var networkHistory = HealthHistory()
    @Published private(set) var diskHistory = HealthHistory()
    private let collector: any SystemHealthCollecting

    init(collector: any SystemHealthCollecting = LiveSystemHealthCollector()) { self.collector = collector }

    func refresh() {
        let sample = collector.snapshot()
        snapshot = sample
        cpuHistory.append(sample.cpuPercent)
        let memoryPercent = sample.memoryTotalBytes > 0 ? Double(sample.memoryUsedBytes) / Double(sample.memoryTotalBytes) * 100 : 0
        memoryHistory.append(memoryPercent)
        networkHistory.append((sample.networkReceiveBytesPerSecond ?? 0) + (sample.networkSendBytesPerSecond ?? 0))
        diskHistory.append((sample.diskReadBytesPerSecond ?? 0) + (sample.diskWriteBytesPerSecond ?? 0))
    }

    func terminate(_ process: SystemProcess, force: Bool) { _ = collector.terminate(pid: process.id, force: force) }
}
