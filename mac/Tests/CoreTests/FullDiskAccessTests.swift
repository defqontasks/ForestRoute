import Foundation
import Testing
@testable import ForestRoute

@Test func fullDiskAccessUsesAnAvailableProbe() {
    let home = URL(fileURLWithPath: "/test-home")
    var paths: [String] = []
    let status = FullDiskAccess.detect(home: home) { url in
        paths.append(url.path)
        if url.lastPathComponent == "Mail" { throw POSIXError(.ENOENT) }
    }
    #expect(status == .available)
    #expect(paths == ["/test-home/Library/Mail", "/test-home/Library/Safari"])
}

@Test func fullDiskAccessDistinguishesDenialFromAbsentProbes() {
    let denied = FullDiskAccess.detect { url in
        throw POSIXError(url.lastPathComponent == "Mail" ? .EPERM : .ENOENT)
    }
    #expect(denied == .likelyMissing)
    #expect(FullDiskAccess.detect { _ in throw POSIXError(.ENOENT) } == .unknown)
}

@Test func fullDiskAccessUsesInjectedSafariProbeForDenial() {
    let home = URL(fileURLWithPath: "/test-home")
    let status = FullDiskAccess.detect(home: home) { url in
        if url.lastPathComponent == "Mail" { throw POSIXError(.ENOENT) }
        #expect(url.path == "/test-home/Library/Safari")
        throw POSIXError(.EACCES)
    }
    #expect(status == .likelyMissing)
}
