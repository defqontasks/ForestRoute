import Darwin
import Foundation

enum ScanWorkerCount {
    static var current: Int {
        let process = ProcessInfo.processInfo
        if let value = process.environment["FORESTROUTE_WORKERS"].flatMap(Int.init), (1...16).contains(value) {
            return value
        }

        let active = process.activeProcessorCount
        let workers = min(performanceCores ?? active, active)
        return min(16, max(4, workers))
    }

    private static var performanceCores: Int? {
        var cores: Int32 = 0
        var size = MemoryLayout.size(ofValue: cores)
        guard sysctlbyname("hw.perflevel0.physicalcpu", &cores, &size, nil, 0) == 0,
              size == MemoryLayout.size(ofValue: cores), cores > 0 else { return nil }
        return Int(cores)
    }
}
