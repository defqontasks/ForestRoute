import AppKit

enum AppIcon {
    static var image: NSImage? {
        AppResource.image(named: "AppIcon", extension: "icns")
    }
}
