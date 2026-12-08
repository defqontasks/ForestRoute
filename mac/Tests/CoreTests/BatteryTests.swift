import Testing
@testable import ForestRoute

@MainActor @Test func hidesBatterySectionWhenNoBatteryIsPresent() {
    #expect(!ModuleRegistry.sections(batteryAvailable: false).contains(where: { $0.id == "battery" }))
}

@Test func parsesIORegistryAndPMSetFixtures() {
    let ioreg = """
    +-o AppleSmartBattery  <class AppleSmartBattery>
      | \"DesignCapacity\" = 5000
      | \"MaxCapacity\" = 4500
      | \"CurrentCapacity\" = 2250
      | \"CycleCount\" = 123
      | \"IsCharging\" = Yes
      | \"ExternalConnected\" = Yes
      | \"Watts\" = 67
    """
    let snapshot = BatteryParser.parse(ioreg: ioreg, pmset: "Now drawing from 'AC Power'\n -InternalBattery-0 (id=1) 50%; charging;")
    #expect(snapshot.hasBattery)
    #expect(snapshot.healthPercent == 90)
    #expect(snapshot.cycleCount == 123)
    #expect(snapshot.designCapacity == 5000)
    #expect(snapshot.fullChargeCapacity == 4500)
    #expect(snapshot.chargePercent == 50)
    #expect(snapshot.state == "Charging")
    #expect(snapshot.adapterAttached == true)
    #expect(snapshot.adapterWatts == 67)
}

@Test func identifiesNoBatteryFixture() {
    #expect(BatteryParser.parse(ioreg: "", pmset: "Now drawing from 'AC Power'") == .unavailable)
}
