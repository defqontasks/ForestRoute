import Foundation

struct VaultCommandResult: Sendable { let status: Int32; let output: Data; let error: Data }
protocol VaultRunning: Sendable { func run(_ command: VaultCommand) throws -> VaultCommandResult }

struct VaultProcessRunner: VaultRunning {
    func run(_ command: VaultCommand) throws -> VaultCommandResult {
        let process = Process(); process.executableURL = URL(fileURLWithPath: command.executable); process.arguments = command.arguments
        let input = Pipe(), output = Pipe(), error = Pipe(); process.standardInput = input; process.standardOutput = output; process.standardError = error
        try process.run()
        if let data = command.standardInput { input.fileHandleForWriting.write(data); input.fileHandleForWriting.write(Data("\n".utf8)) }
        input.fileHandleForWriting.closeFile(); process.waitUntilExit()
        return VaultCommandResult(status: process.terminationStatus, output: output.fileHandleForReading.readDataToEndOfFile(), error: error.fileHandleForReading.readDataToEndOfFile())
    }
}
