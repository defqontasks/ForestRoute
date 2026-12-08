struct ScanProgress: Sendable {
    /// Descendants counted in the scan, including directories and excluding the selected root.
    let itemsScanned: Int
    let filesScanned: Int
    /// Logical bytes, matching the completed tree's logical size.
    let bytesFound: Int64
    let currentPath: String
}
