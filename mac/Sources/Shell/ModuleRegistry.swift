@MainActor
enum ModuleRegistry {
    struct Section: Identifiable {
        let id: String
        let title: String
        let systemImage: String
        let modules: [any AppModule]
        let isCollapsible: Bool

        init(id: String, title: String, systemImage: String,
             modules: [any AppModule], isCollapsible: Bool = false) {
            self.id = id
            self.title = title
            self.systemImage = systemImage
            self.modules = modules
            self.isCollapsible = isCollapsible
        }
    }

    static let diskCleanerModules: [any AppModule] = [
        DiskUsageModule(),
        LargestFilesModule(),
        FileTypesModule(),
        VisualMapModule(),
        DuplicatesModule(),
        OldFilesModule(),
        LeftoversModule(),
        QuickCleanupsModule(),
        CompareModule(),
    ]

    static func sections(batteryAvailable: Bool = BatteryReader.hasBattery()) -> [Section] {
        var result: [Section] = [
        Section(id: "disk-cleaner", title: "Disk Cleaner", systemImage: "broom",
                modules: diskCleanerModules, isCollapsible: true),
        Section(id: "system-health", title: "System Health", systemImage: "heart.text.square",
                modules: [SystemHealthModule()]),
        Section(id: "startup-apps", title: "Startup & Apps", systemImage: "power",
                modules: [StartupAppsModule()]),
        Section(id: "internet-booster", title: "Internet Booster", systemImage: "network",
                modules: [InternetBoosterModule()]),
        Section(id: "privacy", title: "Privacy", systemImage: "hand.raised",
                modules: [PrivacyModule()]),
        Section(id: "vault", title: "Vault", systemImage: "lock.shield",
                modules: [VaultModule()]),
        ]
        if batteryAvailable {
            result.insert(Section(id: "battery", title: "Battery", systemImage: "battery.100percent",
                                  modules: [BatteryModule()]), at: 3)
        }
        return result
    }

    static var modules: [any AppModule] {
        sections().flatMap(\.modules)
    }

    static func module(withID id: String?) -> (any AppModule)? {
        guard let id else { return nil }
        return modules.first { $0.id == id }
    }

    static let defaultModuleID = "disk-usage"
}
