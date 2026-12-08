import Foundation
import Testing
@testable import ForestRoute

@Test func csvQuotesPathsAndNamesAndIncludesScanTotals() {
    let name = "the,\"report\"\r\n.txt"
    let file = DiskNode(url: URL(fileURLWithPath: "/scan/\(name)"), isDirectory: false,
                        logicalSize: 12, allocatedSize: 4096)
    let root = DiskNode(url: URL(fileURLWithPath: "/scan"), isDirectory: true, children: [file])
    #expect(ScanExport.csv(root) ==
            "path,name,isDirectory,logicalBytes,allocatedBytes,itemCount\r\n" +
            "/scan,scan,true,12,4096,1\r\n" +
            "\"/scan/the,\"\"report\"\"\r\n.txt\",\"the,\"\"report\"\"\r\n.txt\",false,12,4096,1\r\n")
}

@Test func jsonExportsNestedTreeWithLeafChildren() throws {
    let file = DiskNode(url: URL(fileURLWithPath: "/scan/folder/file"), isDirectory: false, logicalSize: 42)
    let folder = DiskNode(url: URL(fileURLWithPath: "/scan/folder"), isDirectory: true, children: [file])
    let root = DiskNode(url: URL(fileURLWithPath: "/scan"), isDirectory: true, children: [folder])
    let object = try #require(JSONSerialization.jsonObject(with: ScanExport.json(root)) as? [String: Any])
    #expect(object["path"] as? String == "/scan")
    #expect(object["itemCount"] as? Int == 2)
    let child = try #require((object["children"] as? [[String: Any]])?.first)
    #expect(child["name"] as? String == "folder")
    #expect(child["isDirectory"] as? Bool == true)
    let leaf = try #require((child["children"] as? [[String: Any]])?.first)
    #expect(leaf["logicalBytes"] as? Int == 42)
    #expect(leaf["allocatedBytes"] as? Int == 0)
    #expect((leaf["children"] as? [[String: Any]])?.isEmpty == true)
}

@Test func exportersHandleEmptyTrees() throws {
    #expect(ScanExport.csv(nil) == "path,name,isDirectory,logicalBytes,allocatedBytes,itemCount\r\n")
    #expect(try String(decoding: ScanExport.json(nil), as: UTF8.self) == "null")
    let empty = DiskNode(url: URL(fileURLWithPath: "/empty"), isDirectory: true)
    let object = try #require(JSONSerialization.jsonObject(with: ScanExport.json(empty)) as? [String: Any])
    #expect((object["children"] as? [[String: Any]])?.isEmpty == true)
}
