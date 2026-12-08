import Foundation

struct BatterySnapshot: Equatable, Sendable {
    let hasBattery: Bool
    let healthPercent: Int?
    let cycleCount: Int?
    let designCapacity: Int?
    let fullChargeCapacity: Int?
    let chargePercent: Int?
    let state: String?
    let adapterAttached: Bool?
    let adapterWatts: Int?

    static let unavailable = BatterySnapshot(hasBattery: false, healthPercent: nil, cycleCount: nil,
                                             designCapacity: nil, fullChargeCapacity: nil, chargePercent: nil,
                                             state: nil, adapterAttached: nil, adapterWatts: nil)
}
