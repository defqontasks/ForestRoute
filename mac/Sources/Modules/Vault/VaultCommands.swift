import Foundation

struct VaultCommand: Equatable, Sendable {
    let executable: String
    let arguments: [String]
    /// This is delivered only through the process standard input, never an argument.
    let standardInput: Data?
}

enum VaultCommandBuilder {
    static let hdiutil = "/usr/bin/hdiutil"
    static func create(name: String, folder: URL, sizeGB: Int, cipher: VaultCipher, masterSecret: Data) -> VaultCommand {
        let path = folder.appendingPathComponent(name).appendingPathExtension("sparsebundle").path
        return VaultCommand(executable: hdiutil, arguments: ["create", "-encryption", cipher.rawValue, "-stdinpass", "-type", "SPARSEBUNDLE", "-fs", "APFS", "-size", "\(sizeGB)g", "-volname", name, path], standardInput: masterSecret.base64EncodedData())
    }
    static func attach(bundle: URL, mountPoint: URL? = nil, masterSecret: Data) -> VaultCommand {
        var args = ["attach", "-plist", "-stdinpass"]
        if let mountPoint { args += ["-mountpoint", mountPoint.path] }
        args.append(bundle.path) // Finder-visible: intentionally no -nobrowse.
        return VaultCommand(executable: hdiutil, arguments: args, standardInput: masterSecret.base64EncodedData())
    }
    static func detach(mountPoint: String, force: Bool = false) -> VaultCommand { VaultCommand(executable: hdiutil, arguments: ["detach", mountPoint] + (force ? ["-force"] : []), standardInput: nil) }
    static var info: VaultCommand { VaultCommand(executable: hdiutil, arguments: ["info", "-plist"], standardInput: nil) }
}

enum VaultMountParser {
    static func mountPoint(fromAttachOutput output: String) -> String? {
        mountPoint(fromAttachPlist: Data(output.utf8)) ?? mountPoint(fromTabSeparatedAttachOutput: output)
    }

    static func mountPoint(fromAttachPlist data: Data) -> String? {
        guard let plist = try? PropertyListSerialization.propertyList(from: data, format: nil) as? [String: Any],
              let entities = plist["system-entities"] as? [[String: Any]] else { return nil }
        return entities.compactMap { $0["mount-point"] as? String }.first
    }

    static func mountPoint(fromTabSeparatedAttachOutput output: String) -> String? {
        for line in output.split(whereSeparator: \.isNewline) {
            let columns = line.split(separator: "\t", omittingEmptySubsequences: false)
            if let mountPoint = columns.reversed().first(where: { $0.hasPrefix("/Volumes/") }) {
                return String(mountPoint)
            }
            if line.hasPrefix("/Volumes/") {
                return String(line)
            }
        }
        return nil
    }

    static func detachTarget(fromInfoPlist data: Data, forBundlePath bundlePath: String) -> String? {
        guard let plist = try? PropertyListSerialization.propertyList(from: data, format: nil) as? [String: Any],
              let images = plist["images"] as? [[String: Any]] else { return nil }
        let standardizedBundlePath = URL(fileURLWithPath: bundlePath).standardizedFileURL.path
        guard let image = images.first(where: {
            guard let imagePath = $0["image-path"] as? String else { return false }
            return imagePath == bundlePath || URL(fileURLWithPath: imagePath).standardizedFileURL.path == standardizedBundlePath
        }), let entities = image["system-entities"] as? [[String: Any]] else { return nil }
        return entities.compactMap { entity in
            (entity["mount-point"] as? String) ?? (entity["dev-entry"] as? String)
        }.first
    }

    static func mountedPaths(fromInfoPlist data: Data) -> [String: String] {
        guard let plist = try? PropertyListSerialization.propertyList(from: data, format: nil) as? [String: Any],
              let images = plist["images"] as? [[String: Any]] else { return [:] }
        return images.reduce(into: [:]) { result, image in
            guard let imagePath = image["image-path"] as? String,
                  let entities = image["system-entities"] as? [[String: Any]],
                  let mount = entities.compactMap({ $0["mount-point"] as? String }).first else { return }
            result[imagePath] = mount
        }
    }
}
