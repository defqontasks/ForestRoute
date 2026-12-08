import AppKit

final class DiskUsageOutlineView: NSOutlineView {
    var onFocus: (([UUID]) -> Void)?
    var onTrash: (([UUID], TrashConfirmation) throws -> Void)?
    private let trashConfirmation = TrashConfirmationSheet()

    override func menu(for event: NSEvent) -> NSMenu? {
        let row = row(at: convert(event.locationInWindow, from: nil))
        guard row >= 0, let item = item(atRow: row) as? DiskUsageOutlineItem else { return nil }

        let menu = NSMenu()
        menu.autoenablesItems = false
        menu.addItem(action("Reveal in Finder", #selector(revealInFinder(_:)), for: item))
        menu.addItem(action("Copy Path", #selector(copyPath(_:)), for: item))
        let focus = action("Focus on Folder", #selector(focusOnFolder(_:)), for: item)
        focus.isEnabled = item.node.isDirectory
        menu.addItem(focus)
        menu.addItem(.separator())
        let trash = action("Move to Trash…", #selector(confirmTrash(_:)), for: item)
        trash.isEnabled = onTrash != nil
        menu.addItem(trash)
        return menu
    }

    private func action(_ title: String, _ selector: Selector, for item: DiskUsageOutlineItem) -> NSMenuItem {
        let action = NSMenuItem(title: title, action: selector, keyEquivalent: "")
        action.target = self
        action.representedObject = item
        return action
    }

    @objc private func revealInFinder(_ sender: NSMenuItem) {
        guard let item = sender.representedObject as? DiskUsageOutlineItem else { return }
        NSWorkspace.shared.activateFileViewerSelecting([item.node.url])
    }

    @objc private func copyPath(_ sender: NSMenuItem) {
        guard let item = sender.representedObject as? DiskUsageOutlineItem else { return }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(item.node.url.path, forType: .string)
    }

    @objc private func focusOnFolder(_ sender: NSMenuItem) {
        guard let item = sender.representedObject as? DiskUsageOutlineItem, item.node.isDirectory else { return }
        onFocus?(item.path)
    }

    @objc private func confirmTrash(_ sender: NSMenuItem) {
        guard let item = sender.representedObject as? DiskUsageOutlineItem, let window, let onTrash else { return }
        let risk = LocalDeleteRisk.current(for: item.node)
        trashConfirmation.present(risk: risk, details: item.node.url.path, in: window) { [weak self, weak window] confirmation in
            guard let self, let window else { return }
            self.trash(item.path, confirmation: confirmation, in: window, action: onTrash)
        }
    }

    private func trash(
        _ path: [UUID], confirmation: TrashConfirmation, in window: NSWindow,
        action: ([UUID], TrashConfirmation) throws -> Void
    ) {
        do {
            try action(path, confirmation)
        } catch {
            let failure = NSAlert()
            failure.messageText = "Couldn’t Move to Trash"
            failure.informativeText = error.localizedDescription
            failure.beginSheetModal(for: window)
        }
    }
}
