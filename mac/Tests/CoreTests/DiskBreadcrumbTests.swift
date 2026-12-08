import Foundation
import Testing
@testable import ForestRoute

@Test func breadcrumbsFollowDirectoryAncestors() {
    let file = DiskNode(url: URL(fileURLWithPath: "/scan/folder/nested/file"), isDirectory: false)
    let nested = DiskNode(url: URL(fileURLWithPath: "/scan/folder/nested"), isDirectory: true, children: [file])
    let folder = DiskNode(url: URL(fileURLWithPath: "/scan/folder"), isDirectory: true, children: [nested])
    let root = DiskNode(url: URL(fileURLWithPath: "/scan"), isDirectory: true, children: [folder])
    let path = [root.id, folder.id, nested.id]

    let crumbs = DiskBreadcrumb.folders(in: root, along: path + [file.id])
    #expect(crumbs.map(\.title) == ["scan", "folder", "nested"])
    #expect(crumbs.map(\.path) == [[root.id], [root.id, folder.id], path])
    #expect(DiskBreadcrumb.folders(in: root, along: path + [UUID()]) == crumbs)
    #expect(DiskBreadcrumb.folders(in: root, along: [UUID()]).map(\.id) == [root.id])
}
