import AppKit
import SwiftUI

struct VisualMapPointer: NSViewRepresentable {
    let layout: VisualMapLayout
    let isScanning: Bool
    let onZoom: ([UUID]) -> Void
    let onTrash: (VisualMapLayout.Item, NSWindow) -> Void
    let onHover: (VisualMapLayout.Region?, CGPoint) -> Void

    func makeNSView(context: Context) -> PointerView { PointerView() }

    func updateNSView(_ view: PointerView, context: Context) {
        view.configuration = self
    }

    final class PointerView: NSView {
        var configuration: VisualMapPointer?
        private var area: NSTrackingArea?
        private var pressedPath: [UUID]?

        private struct TrashAction {
            let item: VisualMapLayout.Item
            let perform: (VisualMapLayout.Item, NSWindow) -> Void
        }

        override var isFlipped: Bool { true }

        override func updateTrackingAreas() {
            super.updateTrackingAreas()
            if let area { removeTrackingArea(area) }
            let next = NSTrackingArea(rect: .zero, options: [.mouseMoved, .mouseEnteredAndExited,
                                                            .activeInKeyWindow, .inVisibleRect],
                                      owner: self, userInfo: nil)
            addTrackingArea(next)
            area = next
        }

        override func mouseMoved(with event: NSEvent) {
            let point = convert(event.locationInWindow, from: nil)
            configuration?.onHover(configuration?.layout.region(at: point), point)
        }

        override func mouseEntered(with event: NSEvent) { mouseMoved(with: event) }

        override func mouseExited(with event: NSEvent) { configuration?.onHover(nil, .zero) }

        override func mouseDown(with event: NSEvent) {
            pressedPath = item(at: event)?.path
        }

        override func mouseUp(with event: NSEvent) {
            defer { pressedPath = nil }
            guard let item = item(at: event), item.path == pressedPath,
                  item.node?.isDirectory == true else { return }
            configuration?.onZoom(item.path)
        }

        override func menu(for event: NSEvent) -> NSMenu? {
            guard let configuration, let item = item(at: event), item.node != nil else { return nil }
            let menu = NSMenu()
            menu.autoenablesItems = false
            menu.addItem(menuItem("Reveal in Finder", action: #selector(reveal(_:)), for: item))
            menu.addItem(menuItem("Copy Path", action: #selector(copyPath(_:)), for: item))
            menu.addItem(.separator())
            let trash = menuItem("Move to Trash…", action: #selector(trash(_:)), for: item)
            trash.representedObject = TrashAction(item: item, perform: configuration.onTrash)
            trash.isEnabled = !configuration.isScanning
            menu.addItem(trash)
            return menu
        }

        private func item(at event: NSEvent) -> VisualMapLayout.Item? {
            configuration?.layout.region(at: convert(event.locationInWindow, from: nil))?.item
        }

        private func menuItem(_ title: String, action: Selector, for item: VisualMapLayout.Item) -> NSMenuItem {
            let menuItem = NSMenuItem(title: title, action: action, keyEquivalent: "")
            menuItem.target = self
            menuItem.representedObject = item
            return menuItem
        }

        @objc private func reveal(_ sender: NSMenuItem) {
            guard let item = sender.representedObject as? VisualMapLayout.Item, let node = item.node else { return }
            NSWorkspace.shared.activateFileViewerSelecting([node.url])
        }

        @objc private func copyPath(_ sender: NSMenuItem) {
            guard let item = sender.representedObject as? VisualMapLayout.Item, let node = item.node else { return }
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(node.url.path, forType: .string)
        }

        @objc private func trash(_ sender: NSMenuItem) {
            guard let action = sender.representedObject as? TrashAction, let window else { return }
            action.perform(action.item, window)
        }
    }
}
