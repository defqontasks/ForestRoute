import AppKit

@MainActor
final class TrashConfirmationSheet: NSObject {
    private weak var dangerTrashButton: NSButton?

    func present(
        risk: DeleteRisk, details: String, in window: NSWindow,
        onConfirm: @escaping (TrashConfirmation) -> Void
    ) {
        guard window.attachedSheet == nil else { return }
        let confirmation = TrashConfirmation.initial(for: risk.level)
        let alert = NSAlert()
        alert.messageText = switch risk.level {
        case .safe: "Safe — Move to Trash?"
        case .caution: "Caution — Review before moving to Trash"
        case .danger: "Danger — Extra confirmation required"
        }
        alert.informativeText = "\(risk.reason)\n\n\(details)"
        alert.alertStyle = risk.level == .safe ? .informational : .warning
        alert.icon = riskIcon(for: risk.level)
        let proceed = alert.addButton(withTitle: confirmation == nil ? "Continue…" : "Move to Trash")
        proceed.hasDestructiveAction = risk.level == .caution
        addDefaultCancel(to: alert)

        alert.beginSheetModal(for: window) { [weak self, weak window] response in
            guard response == .alertFirstButtonReturn, let self, let window else { return }
            if let confirmation {
                onConfirm(confirmation)
            } else {
                self.confirmDanger(risk: risk, details: details, in: window, onConfirm: onConfirm)
            }
        }
    }

    private func confirmDanger(
        risk: DeleteRisk, details: String, in window: NSWindow, onConfirm: @escaping (TrashConfirmation) -> Void
    ) {
        let alert = NSAlert()
        alert.messageText = "Danger — Confirm Move to Trash"
        alert.informativeText = "\(risk.reason)\n\n\(details)"
        alert.alertStyle = .critical
        alert.icon = riskIcon(for: .danger)
        let acknowledgement = NSButton(
            checkboxWithTitle: "I understand this may break macOS or apps, or remove important data.",
            target: self,
            action: #selector(updateDangerTrashButton(_:))
        )
        alert.accessoryView = acknowledgement
        let trash = alert.addButton(withTitle: "Move to Trash")
        trash.hasDestructiveAction = true
        trash.isEnabled = false
        dangerTrashButton = trash
        addDefaultCancel(to: alert)
        alert.beginSheetModal(for: window) { [weak self] response in
            self?.dangerTrashButton = nil
            guard let confirmation = TrashConfirmation.dangerResponse(
                didConfirm: response == .alertFirstButtonReturn, didAcknowledge: acknowledgement.state == .on
            ) else { return }
            onConfirm(confirmation)
        }
    }

    private func riskIcon(for level: DeleteRiskLevel) -> NSImage? {
        let symbol: String
        let color: NSColor
        switch level {
        case .safe:
            symbol = "trash.circle"
            color = NSColor(ForestTheme.lime)
        case .caution:
            symbol = "exclamationmark.triangle"
            color = NSColor(ForestTheme.amber)
        case .danger:
            symbol = "exclamationmark.octagon"
            color = NSColor(ForestTheme.danger)
        }
        return NSImage(systemSymbolName: symbol, accessibilityDescription: nil)?
            .withSymbolConfiguration(.init(paletteColors: [color]))
    }

    @objc private func updateDangerTrashButton(_ sender: NSButton) {
        dangerTrashButton?.isEnabled = sender.state == .on
    }

    private func addDefaultCancel(to alert: NSAlert) {
        let cancel = alert.addButton(withTitle: "Cancel")
        alert.buttons[0].keyEquivalent = ""
        cancel.keyEquivalent = "\r"
        alert.window.defaultButtonCell = cancel.cell as? NSButtonCell
    }
}
