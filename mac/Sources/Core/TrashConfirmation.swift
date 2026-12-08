enum TrashConfirmation: Sendable {
    case confirmedSafe
    case confirmedCaution
    case acknowledgedDanger

    static func initial(for level: DeleteRiskLevel) -> Self? {
        switch level {
        case .safe: .confirmedSafe
        case .caution: .confirmedCaution
        case .danger: nil
        }
    }

    func permits(_ level: DeleteRiskLevel) -> Bool {
        switch self {
        case .confirmedSafe: level == .safe
        case .confirmedCaution: level <= .caution
        case .acknowledgedDanger: true
        }
    }

    static func dangerResponse(didConfirm: Bool, didAcknowledge: Bool) -> Self? {
        guard didConfirm && didAcknowledge else { return nil }
        return .acknowledgedDanger
    }
}
