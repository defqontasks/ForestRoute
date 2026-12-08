import Darwin
import Foundation

enum ProcessNames {
    static func running() -> Set<String> {
        if let names = fromKernel() { return names }

        let process = Process()
        let output = Pipe()
        process.executableURL = URL(filePath: "/bin/ps")
        process.arguments = ["-axco", "comm="]
        process.standardOutput = output
        process.standardError = FileHandle.nullDevice
        do {
            try process.run()
        } catch {
            return []
        }
        let data = output.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else { return [] }
        return Set(String(decoding: data, as: UTF8.self).split(whereSeparator: \.isNewline).map {
            ($0.trimmingCharacters(in: .whitespaces) as NSString).lastPathComponent
        })
    }

    private static func fromKernel() -> Set<String>? {
        var mib: [Int32] = [CTL_KERN, KERN_PROC, KERN_PROC_ALL, 0]
        let count = UInt32(mib.count)
        let stride = MemoryLayout<kinfo_proc>.stride
        for _ in 0..<3 {
            var size = 0
            guard sysctl(&mib, count, nil, &size, nil, 0) == 0 else { return nil }
            var processes = Array(repeating: kinfo_proc(), count: size / stride + 32)
            let status = processes.withUnsafeMutableBytes { buffer in
                size = buffer.count
                return sysctl(&mib, count, buffer.baseAddress, &size, nil, 0)
            }
            if status == 0 {
                return Set(processes.prefix(size / stride).compactMap { process in
                    let command = withUnsafeBytes(of: process.kp_proc.p_comm) { bytes in
                        String(decoding: bytes.prefix { $0 != 0 }, as: UTF8.self)
                    }
                    guard !command.isEmpty else { return nil }
                    if command.utf8.count < MAXCOMLEN { return command }
                    // Resolve the executable basename when p_comm may have been truncated.
                    var path = [UInt8](repeating: 0, count: 4 * Int(MAXPATHLEN))
                    guard proc_pidpath(process.kp_proc.p_pid, &path, UInt32(path.count)) > 0 else { return nil }
                    let executable = String(decoding: path.prefix { $0 != 0 }, as: UTF8.self)
                    return (executable as NSString).lastPathComponent
                })
            }
            guard errno == ENOMEM else { return nil }
        }
        return nil
    }
}
