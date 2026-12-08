import AppKit

enum AppResource {
    static func image(named name: String, extension fileExtension: String) -> NSImage? {
        let mainBundle = Bundle.main
        if let url = mainBundle.url(forResource: name, withExtension: fileExtension),
           let image = NSImage(contentsOf: url) {
            return image
        }

        // SwiftPM puts resources beside the development executable. Looking up the
        // bundle explicitly allows a missing image without trapping in Bundle.module.
        guard mainBundle.bundleURL.pathExtension != "app",
              let executable = mainBundle.executableURL else { return nil }
        let bundleURL = executable.resolvingSymlinksInPath().deletingLastPathComponent()
            .appendingPathComponent("ForestRoute_ForestRoute.bundle")
        guard let url = Bundle(url: bundleURL)?.url(forResource: name, withExtension: fileExtension) else {
            return nil
        }
        return NSImage(contentsOf: url)
    }
}
