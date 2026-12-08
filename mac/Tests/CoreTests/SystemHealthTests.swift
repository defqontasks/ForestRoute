import Testing
@testable import ForestRoute

@Test func filtersAndSortsProcesses() {
    let processes = [SystemProcess(id: 3, name: "Beta", cpuPercent: 2, memoryBytes: 30, user: "sam"), SystemProcess(id: 2, name: "Alpha", cpuPercent: 9, memoryBytes: 20, user: "root")]
    #expect(SystemHealthFiltering.processes(processes, matching: "", sort: .cpu).map(\.id) == [2, 3])
    #expect(SystemHealthFiltering.processes(processes, matching: "sam", sort: .name).map(\.id) == [3])
}

@Test func keepsBoundedHealthHistory() {
    var history = HealthHistory(limit: 2); history.append(1); history.append(2); history.append(3)
    #expect(history.values == [2, 3])
}
