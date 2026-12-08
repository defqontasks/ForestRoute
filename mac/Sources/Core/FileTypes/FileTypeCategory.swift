import Foundation
import UniformTypeIdentifiers

enum FileTypeCategory: String, CaseIterable, Sendable {
    case images = "Images"
    case video = "Video"
    case audio = "Audio"
    case documents = "Documents"
    case archives = "Archives"
    case code = "Code"
    case apps = "Apps/Bundles"
    case diskImages = "Disk images"
    case other = "Other"

    static func fileExtension(of node: DiskNode) -> String {
        (node.name as NSString).pathExtension.lowercased()
    }

    static func classify(fileExtension: String) -> Self {
        guard !fileExtension.isEmpty else { return .other }
        let ext = fileExtension.lowercased()
        let fallback = extensions[ext]
        if let type = UTType(filenameExtension: ext), !type.isDynamic {
            if type.conforms(to: .diskImage) { return .diskImages }
            if type.conforms(to: .bundle) || type.conforms(to: .application) { return .apps }
            if type.conforms(to: .image) { return .images }
            if type.conforms(to: .movie) || type.conforms(to: .video) { return .video }
            if type.conforms(to: .audio) { return .audio }
            if type.conforms(to: .archive) { return .archives }
            if type.conforms(to: .sourceCode) { return .code }
            if type.conforms(to: .pdf) || type.conforms(to: .spreadsheet)
                || type.conforms(to: .presentation) || type.conforms(to: .text) {
                return fallback ?? .documents
            }
        }
        return fallback ?? .other
    }

    static func isBundle(fileExtension: String) -> Bool {
        if fileExtension == "sparsebundle" || extensions[fileExtension] == .apps { return true }
        guard !fileExtension.isEmpty, let type = UTType(filenameExtension: fileExtension), !type.isDynamic else {
            return false
        }
        return type.conforms(to: .bundle)
    }

    private static let extensions: [String: Self] = {
        let groups: [(Self, String)] = [
            (.images, "avif heic jpeg jpg png raw webp"),
            (.video, "avi mkv mov mp4 mpeg webm"),
            (.audio, "aac alac flac m4a mp3 ogg opus wav"),
            (.documents, "csv doc docx epub key md numbers odt pages pdf ppt pptx rtf txt xls xlsx"),
            (.archives, "7z bz2 gz rar tar tgz xz zip zst"),
            (.code, "c cpp css go h hpp html java js json jsx lua m mm php py rb rs sh sql swift ts tsx vue xml yaml yml"),
            (.apps, "app appex bundle framework kext plugin"),
            (.diskImages, "dmg img iso sparsebundle sparseimage vdi vhd vhdx vmdk"),
        ]
        return Dictionary(uniqueKeysWithValues: groups.flatMap { category, list in
            list.split(separator: " ").map { (String($0), category) }
        })
    }()
}
