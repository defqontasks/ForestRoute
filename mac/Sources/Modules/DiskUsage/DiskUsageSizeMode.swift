enum DiskUsageSizeMode: String, CaseIterable {
    case logical = "Logical"
    case allocated = "Allocated"

    var alternate: Self {
        self == .logical ? .allocated : .logical
    }

    func bytes(in node: DiskNode) -> Int64 {
        switch self {
        case .logical: node.logicalSize
        case .allocated: node.allocatedSize
        }
    }
}
