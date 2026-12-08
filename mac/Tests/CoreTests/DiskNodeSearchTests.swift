import Foundation
import Testing
@testable import ForestRoute

@Test func nameSearchKeepsMatchesAndTheirAncestors() throws {
    let match = DiskNode(url: URL(fileURLWithPath: "/scan/folder/Report.TXT"), isDirectory: false, logicalSize: 10)
    let other = DiskNode(url: URL(fileURLWithPath: "/scan/folder/notes"), isDirectory: false, logicalSize: 25)
    let folder = DiskNode(url: URL(fileURLWithPath: "/scan/folder"), isDirectory: true, children: [match, other])
    let nested = DiskNode(url: URL(fileURLWithPath: "/scan/reports/other"), isDirectory: false)
    let sibling = DiskNode(url: URL(fileURLWithPath: "/scan/reports"), isDirectory: true, children: [nested])
    let unrelated = DiskNode(url: URL(fileURLWithPath: "/scan/images"), isDirectory: true)
    let root = DiskNode(url: URL(fileURLWithPath: "/scan"), isDirectory: true, children: [folder, sibling, unrelated])

    let filtered = try #require(try root.matchingTree("rEPorT"))
    #expect(filtered.id == root.id)
    #expect(filtered.logicalSize == root.logicalSize)
    #expect(filtered.children.map(\.id) == [folder.id, sibling.id])
    #expect(filtered.children.first(where: { $0.id == folder.id })?.children.map(\.id) == [match.id])
    #expect(filtered.children.first(where: { $0.id == sibling.id })?.children.isEmpty == true)
    #expect(try root.matchingTree("missing") == nil)
    #expect(try root.matchingTree("")?.node(at: [folder.id, other.id][...])?.id == other.id)
}

@Test func nameSearchCanBeCancelled() async {
    let root = DiskNode(url: URL(fileURLWithPath: "/scan"), isDirectory: true)
    let result = await Task {
        withUnsafeCurrentTask { $0?.cancel() }
        return try root.matchingTree("scan")
    }.result
    guard case .failure(let error) = result else {
        Issue.record("Expected cancellation")
        return
    }
    #expect(error is CancellationError)
}
