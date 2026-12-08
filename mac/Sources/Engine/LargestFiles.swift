import Foundation

enum LargestFiles {
    /// Finds the largest matching files in O(n log k) time with O(k) heap storage.
    static func ranked(
        in root: DiskNode, limit: Int, filter: String = "", riskContext: DeleteRiskContext,
        descendsInto: (DiskNode) -> Bool = { _ in true }, includes: (DiskNode) -> Bool = { _ in true }
    ) throws -> [LargestFile] {
        try candidates(in: root, limit: limit, filter: filter, descendsInto: descendsInto, includes: includes)
            .map { candidate in
                let url = candidate.node.url
                return LargestFile(
                    node: candidate.node, nodePath: candidate.path, url: url,
                    risk: DeleteRisk.classify(url: url, isDirectory: candidate.node.isDirectory, context: riskContext)
                )
            }
    }

    static func nodes(in root: DiskNode, limit: Int) throws -> [DiskNode] {
        try candidates(in: root, limit: limit, filter: "", descendsInto: { _ in true }, includes: { _ in true })
            .map(\.node)
    }

    private static func candidates(
        in root: DiskNode, limit: Int, filter: String,
        descendsInto: (DiskNode) -> Bool, includes: (DiskNode) -> Bool
    ) throws -> [Candidate] {
        guard limit > 0 else { return [] }
        let query = filter.trimmingCharacters(in: .whitespacesAndNewlines)
        var heap: [Candidate] = []
        var ancestors: [UUID] = []

        func visit(_ node: DiskNode) throws {
            try Task.checkCancellation()
            if node.isDirectory && descendsInto(node) {
                ancestors.append(node.id)
                defer { ancestors.removeLast() }
                for child in node.children {
                    try visit(child)
                }
                return
            }

            if heap.count == limit, !ranksHigher(node, than: heap[0].node) { return }
            guard includes(node) else { return }
            if !query.isEmpty, !node.name.localizedStandardContains(query),
               !node.url.path.localizedStandardContains(query) { return }

            let candidate = Candidate(node: node, path: ancestors + [node.id])
            if heap.count < limit {
                heap.append(candidate)
                siftUp(&heap)
            } else {
                heap[0] = candidate
                siftDown(&heap)
            }
        }

        try visit(root)
        return heap.sorted { ranksHigher($0.node, than: $1.node) }
    }

    private struct Candidate {
        let node: DiskNode
        let path: [UUID]
    }

    private static func ranksHigher(_ lhs: DiskNode, than rhs: DiskNode) -> Bool {
        if lhs.allocatedSize != rhs.allocatedSize { return lhs.allocatedSize > rhs.allocatedSize }
        return lhs.id < rhs.id
    }

    // Keep the lowest-ranked candidate at the root so replacement costs O(log k).
    private static func siftUp(_ heap: inout [Candidate]) {
        var index = heap.count - 1
        while index > 0 {
            let parent = (index - 1) / 2
            guard ranksHigher(heap[parent].node, than: heap[index].node) else { return }
            heap.swapAt(parent, index)
            index = parent
        }
    }

    private static func siftDown(_ heap: inout [Candidate]) {
        var index = 0
        while index < heap.count / 2 {
            let left = index * 2 + 1
            let right = left + 1
            let lower = right < heap.count && ranksHigher(heap[left].node, than: heap[right].node) ? right : left
            guard ranksHigher(heap[index].node, than: heap[lower].node) else { return }
            heap.swapAt(index, lower)
            index = lower
        }
    }
}
