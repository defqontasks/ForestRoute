import Darwin
import Foundation
import IOKit

protocol SystemHealthCollecting: Sendable {
    func snapshot() -> SystemHealthSnapshot
    func terminate(pid: Int32, force: Bool) -> Bool
}

/// Public, unprivileged host statistics only. SMART and temperature sensors deliberately stay unavailable.
final class LiveSystemHealthCollector: SystemHealthCollecting, @unchecked Sendable {
    private var previousCPU: [UInt32]?
    private var previousProcessCPU: [Int32: UInt64] = [:]
    private var previousNetwork: (received: UInt64, sent: UInt64)?
    private var previousDisk: (read: UInt64, written: UInt64)?
    private var previousUptime = ProcessInfo.processInfo.systemUptime

    func snapshot() -> SystemHealthSnapshot {
        let now = ProcessInfo.processInfo.systemUptime
        let elapsed = max(0.1, now - previousUptime)
        previousUptime = now
        let network = networkRate(elapsed: elapsed)
        let disk = diskRate(elapsed: elapsed)
        return SystemHealthSnapshot(
            cpuPercent: cpuPercent(),
            memoryUsedBytes: memoryUsage().used,
            memoryTotalBytes: memoryUsage().total,
            diskReadBytesPerSecond: disk.read,
            diskWriteBytesPerSecond: disk.written,
            networkReceiveBytesPerSecond: network.received,
            networkSendBytesPerSecond: network.sent,
            processes: processes(elapsed: elapsed),
            drives: drives()
        )
    }

    func terminate(pid: Int32, force: Bool) -> Bool {
        kill(pid, force ? SIGKILL : SIGTERM) == 0
    }

    private func cpuPercent() -> Double {
        var info = host_cpu_load_info()
        let wordCount = MemoryLayout<host_cpu_load_info>.size / MemoryLayout<integer_t>.size
        var count = mach_msg_type_number_t(wordCount)
        let status = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: wordCount) {
                host_statistics(mach_host_self(), HOST_CPU_LOAD_INFO, $0, &count)
            }
        }
        guard status == KERN_SUCCESS else { return 0 }
        let ticks = [info.cpu_ticks.0, info.cpu_ticks.1, info.cpu_ticks.2, info.cpu_ticks.3]
        defer { previousCPU = ticks }
        guard let previousCPU else { return 0 }
        let total = zip(ticks, previousCPU).reduce(UInt32(0)) { $0 + ($1.0 &- $1.1) }
        let idle = ticks[2] &- previousCPU[2]
        return total == 0 ? 0 : max(0, min(100, Double(total - idle) / Double(total) * 100))
    }

    private func memoryUsage() -> (used: Int64, total: Int64) {
        let total = Int64(ProcessInfo.processInfo.physicalMemory)
        var info = vm_statistics64()
        let wordCount = MemoryLayout<vm_statistics64>.size / MemoryLayout<integer_t>.size
        var count = mach_msg_type_number_t(wordCount)
        let status = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: wordCount) {
                host_statistics64(mach_host_self(), HOST_VM_INFO64, $0, &count)
            }
        }
        guard status == KERN_SUCCESS else { return (0, total) }
        let pageSize = Int64(getpagesize())
        let available = Int64(info.free_count + info.inactive_count + info.speculative_count) * pageSize
        return (max(0, total - available), total)
    }

    private func processes(elapsed: TimeInterval) -> [SystemProcess] {
        let count = proc_listpids(UInt32(PROC_ALL_PIDS), 0, nil, 0)
        guard count > 0 else { return [] }
        var pids = Array(repeating: pid_t(0), count: Int(count))
        let bytes = pids.withUnsafeMutableBytes { proc_listpids(UInt32(PROC_ALL_PIDS), 0, $0.baseAddress, Int32($0.count)) }
        guard bytes > 0 else { return [] }
        var result: [SystemProcess] = []
        for pid in pids where pid > 0 {
            var info = proc_taskallinfo()
            let received = proc_pidinfo(pid, PROC_PIDTASKALLINFO, 0, &info, Int32(MemoryLayout<proc_taskallinfo>.size))
            guard received == MemoryLayout<proc_taskallinfo>.size else { continue }
            let name = withUnsafePointer(to: info.pbsd.pbi_name) { ptr -> String in
                ptr.withMemoryRebound(to: CChar.self, capacity: Int(MAXCOMLEN)) { String(cString: $0) }
            }
            let totalCPU = info.ptinfo.pti_total_user + info.ptinfo.pti_total_system
            let prior = previousProcessCPU[pid] ?? totalCPU
            previousProcessCPU[pid] = totalCPU
            let cpu = Double(totalCPU - prior) / (elapsed * 1_000_000_000) * 100
            let username = getpwuid(info.pbsd.pbi_uid).map { String(cString: $0.pointee.pw_name) } ?? String(info.pbsd.pbi_uid)
            result.append(SystemProcess(id: pid, name: name.isEmpty ? "Process \(pid)" : name,
                                        cpuPercent: max(0, cpu), memoryBytes: Int64(info.ptinfo.pti_resident_size), user: username))
        }
        return result
    }

    private func drives() -> [HealthDrive] {
        let keys: Set<URLResourceKey> = [.volumeNameKey, .volumeTotalCapacityKey, .volumeAvailableCapacityKey]
        return (FileManager.default.mountedVolumeURLs(includingResourceValuesForKeys: Array(keys), options: [.skipHiddenVolumes]) ?? []).compactMap { url in
            guard let values = try? url.resourceValues(forKeys: keys), let total = values.volumeTotalCapacity, let available = values.volumeAvailableCapacity else { return nil }
            return HealthDrive(id: url.path, name: values.volumeName ?? url.lastPathComponent, path: url.path, totalBytes: Int64(total), availableBytes: Int64(available))
        }.sorted { $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending }
    }

    private func networkRate(elapsed: TimeInterval) -> (received: Double?, sent: Double?) {
        var interfaces: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&interfaces) == 0, let interfaces else { return (nil, nil) }
        defer { freeifaddrs(interfaces) }
        var received: UInt64 = 0
        var sent: UInt64 = 0
        var current: UnsafeMutablePointer<ifaddrs>? = interfaces
        while let item = current {
            let interface = item.pointee
            if interface.ifa_addr?.pointee.sa_family == UInt8(AF_LINK), let data = interface.ifa_data {
                let counters = data.assumingMemoryBound(to: if_data.self).pointee
                received &+= UInt64(counters.ifi_ibytes)
                sent &+= UInt64(counters.ifi_obytes)
            }
            current = interface.ifa_next
        }
        defer { previousNetwork = (received, sent) }
        guard let previousNetwork else { return (0, 0) }
        return (Double(received &- previousNetwork.received) / elapsed, Double(sent &- previousNetwork.sent) / elapsed)
    }

    private func diskRate(elapsed: TimeInterval) -> (read: Double?, written: Double?) {
        var iterator: io_iterator_t = 0
        guard IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("IOBlockStorageDriver"), &iterator) == KERN_SUCCESS else { return (nil, nil) }
        defer { IOObjectRelease(iterator) }
        var read: UInt64 = 0
        var written: UInt64 = 0
        var service = IOIteratorNext(iterator)
        while service != 0 {
            if let statistics = IORegistryEntryCreateCFProperty(service, "Statistics" as CFString, kCFAllocatorDefault, 0)?.takeRetainedValue() as? [String: Any] {
                read &+= (statistics["Bytes (Read)"] as? NSNumber)?.uint64Value ?? 0
                written &+= (statistics["Bytes (Written)"] as? NSNumber)?.uint64Value ?? 0
            }
            IOObjectRelease(service)
            service = IOIteratorNext(iterator)
        }
        defer { previousDisk = (read, written) }
        guard let previousDisk else { return (0, 0) }
        return (Double(read &- previousDisk.read) / elapsed, Double(written &- previousDisk.written) / elapsed)
    }
}
