import Foundation

enum LeftoverMatcher {
    // Exact names after normalization. Keep this list limited to macOS and shared components.
    private static let excludedNames: Set<String> = [
        "adobe", "apple", "applepushservice", "addressbook", "applicationstate", "appstore",
        "assistant", "biome", "calendars", "callhistorydb", "callhistorytransactions",
        "clouddocs", "cloudkit", "colorsync", "configurationprofiles", "contacts",
        "coreduet", "corespotlight", "crashreporter", "desktoppictures", "diagnosticreports",
        "differentialprivacy", "dock", "familycircle", "familycircled", "fileprovider",
        "finder", "fontregistry", "geoservices", "google", "icloud", "keychains", "knowledge",
        "launchservices", "locationd", "metadata", "mobilesync", "mobilemeaccounts",
        "photolibrary", "reminders", "safari", "spotlight", "suggestions", "syncservices",
        "systemconfiguration", "trustd", "webkit",
    ]
    private static let excludedIdentifiers: Set<String> = [
        "com.apple", "com.google.googleupdater", "com.google.keystone", "com.microsoft.autoupdate",
        "regid.1986-12.com.adobe", "ubf8t346g9.office",
    ]

    private static let componentNames: Set<String> = [
        "agent", "daemon", "extension", "helper", "loginitem", "renderer", "service",
        "updater", "widget", "xpc",
    ]
    private static let sharedWords: Set<String> = [
        "common", "framework", "frameworks", "libraries", "library", "plugin", "plugins",
        "runtime", "sdk", "shared", "support", "webkit",
    ]

    static func lookupBundleIDs(for candidates: [LeftoverCandidate], installedApps: [InstalledApp]) -> Set<String> {
        let installedIDs = Set(installedApps.compactMap { $0.bundleID?.lowercased() })
        var ids: Set<String> = []
        for candidate in candidates {
            var id = normalized(candidate.name, allowPlainTeamSuffix: candidate.kind == .groupContainers)
            let folded = id.lowercased()
            guard !hasIDPrefix(folded, in: installedIDs),
                  !hasIDPrefix(folded, in: excludedIdentifiers) else { continue }
            while isBundleID(id) {
                ids.insert(id)
                guard let separator = id.lastIndex(of: ".") else { break }
                id.removeSubrange(separator...)
            }
        }
        return ids
    }

    static func match(
        installedApps: [InstalledApp], candidates: [LeftoverCandidate], executableNames: Set<String> = []
    ) -> [LeftoverGroup] {
        let installedIDs = Set(installedApps.compactMap { $0.bundleID.map { normalized($0).lowercased() } })
        let installedNames = Set(installedApps.flatMap { app in
            ([app.name, app.path.deletingPathExtension().lastPathComponent] + app.alternateNames).map(nameKey)
        }).union(executableNames.map(nameKey))
        let installedVendors = Set(installedIDs.compactMap { vendor(in: $0) })

        var groups: [String: [(name: String, bundleID: String?, candidate: LeftoverCandidate)]] = [:]
        for candidate in candidates {
            guard !candidate.name.hasPrefix("."), !candidate.url.lastPathComponent.hasPrefix(".") else { continue }
            let name = normalized(candidate.name, allowPlainTeamSuffix: candidate.kind == .groupContainers)
            let folded = name.lowercased()
            let plainKey = nameKey(name)
            guard !plainKey.isEmpty, !excludedNames.contains(plainKey),
                  !hasIDPrefix(strippingFileSuffix(candidate.name).lowercased(), in: excludedIdentifiers),
                  !hasIDPrefix(folded, in: excludedIdentifiers),
                  !installedNames.contains(plainKey), !hasIDPrefix(folded, in: installedIDs)
            else { continue }

            let bundleID = isBundleID(name) ? productID(folded) : nil
            let key = bundleID.map { "bundle:" + $0 } ?? "name:" + plainKey
            groups[key, default: []].append((name, bundleID, candidate))
        }


        // A plain name can corroborate one bundle ID. Keep it separate if vendors share the same product name.
        let byProduct = Dictionary(grouping: groups.keys.filter { $0.hasPrefix("bundle:") }) { key in
            nameKey(String(key.split(separator: ".").last ?? ""))
        }
        for (product, keys) in byProduct where keys.count == 1 {
            if let plain = groups.removeValue(forKey: "name:" + product) {
                groups[keys[0], default: []].append(contentsOf: plain)
            }
        }

        return groups.keys.sorted().compactMap { key -> LeftoverGroup? in
            guard let entries = groups[key], let first = entries.first else { return nil }
            let bundleID = first.bundleID
            let vendor = bundleID.flatMap { Self.vendor(in: $0) }
            let name: String
            let plainName = entries.first(where: { $0.bundleID == nil })?.name
            if let plainName {
                name = plainName
            } else if let bundleID {
                let productIndex = bundleID.split(separator: ".").count - 1
                let product = first.name.split(separator: ".")[productIndex]
                name = product == product.lowercased() ? product.capitalized : String(product)
            } else {
                name = first.name
            }
            let confidence: LeftoverGroup.Confidence
            let reason: String
            let words = bundleID.map { Set($0.split(whereSeparator: { $0 == "." || $0 == "-" }).map(String.init)) }
                ?? Set(name.lowercased().split(whereSeparator: { !$0.isLetter && !$0.isNumber }).map(String.init))
            if !words.isDisjoint(with: sharedWords) {
                confidence = .low
                reason = "The name may refer to a shared component."
            } else if let vendor {
                confidence = installedVendors.contains(vendor) ? .medium : .high
                reason = confidence == .medium
                    ? "An installed app shares the vendor, but no installed bundle ID matches this product."
                    : "No installed app matches this bundle ID or vendor."
            } else if words.count <= 1 || nameKey(name).count <= 4 {
                confidence = .low
                reason = "The name is too short or ambiguous to identify an app reliably."
            } else {
                confidence = .medium
                reason = "The folder name does not match any installed app name."
            }
            var reasons = [reason]
            if bundleID != nil, plainName != nil {
                reasons.append("A folder name also matches the guessed product name.")
            }
            return LeftoverGroup(
                id: key, displayName: name, guessedBundleID: bundleID, vendor: vendor, confidence: confidence,
                reasons: reasons, members: entries.map(\.candidate).sorted { $0.url.path < $1.url.path }
            )
        }
    }

    private static func strippingFileSuffix(_ input: String) -> String {
        var name = input.trimmingCharacters(in: .whitespacesAndNewlines)
        for suffix in [".plist", ".savedstate", ".binarycookies"] where name.lowercased().hasSuffix(suffix) {
            name.removeLast(suffix.count)
        }
        return name
    }

    private static func normalized(_ input: String, allowPlainTeamSuffix: Bool = false) -> String {
        var name = strippingFileSuffix(input)
        while true {
            if name.lowercased().hasPrefix("group.") {
                name.removeFirst("group.".count)
            } else if let match = name.prefixMatch(of: /^[A-Za-z0-9]{10}\./),
                      name[match.range].contains(where: { $0.isUppercase || $0.isNumber }) {
                let suffix = String(name[match.range.upperBound...])
                guard allowPlainTeamSuffix || isBundleID(suffix) else { return name }
                name = suffix
            } else {
                return name
            }
        }
    }

    private static func nameKey(_ name: String) -> String {
        name.lowercased().precomposedStringWithCanonicalMapping.filter { !$0.isWhitespace && $0 != "-" }
    }

    private static func hasIDPrefix(_ name: String, in installedIDs: Set<String>) -> Bool {
        var prefix = name
        while !prefix.isEmpty {
            if installedIDs.contains(prefix) { return true }
            guard let separator = prefix.lastIndex(of: ".") else { break }
            prefix.removeSubrange(separator...)
        }
        return false
    }

    private static func isBundleID(_ name: String) -> Bool {
        name.wholeMatch(of: /^[A-Za-z]{2,}\.[A-Za-z][A-Za-z0-9-]*(\.[A-Za-z0-9-]+)+$/) != nil
    }

    private static func vendor(in id: String) -> String? {
        guard isBundleID(id) else { return nil }
        return id.split(separator: ".").prefix(2).joined(separator: ".")
    }

    private static func productID(_ id: String) -> String {
        let parts = id.split(separator: ".")
        let component = parts.indices.dropFirst(3).first { index in
            componentNames.contains(String(parts[index]))
        } ?? parts.endIndex
        return parts.prefix(upTo: component).joined(separator: ".")
    }
}
