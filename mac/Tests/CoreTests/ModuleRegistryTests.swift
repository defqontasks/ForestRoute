import Testing
@testable import ForestRoute

@MainActor
@Test func selectedModuleIDResolvesEachRegisteredModule() {
    let modules = ModuleRegistry.sections(batteryAvailable: false).flatMap(\.modules)

    for module in modules {
        #expect(ModuleRegistry.module(withID: module.id)?.id == module.id)
    }

    #expect(ModuleRegistry.module(withID: nil) == nil)
    #expect(ModuleRegistry.module(withID: "missing-module") == nil)
}

@Test func toolkitViewModesHaveStableStoredValuesAndTitles() {
    #expect(ToolkitViewMode.basic.rawValue == "basic")
    #expect(ToolkitViewMode.advanced.rawValue == "advanced")
    #expect(ToolkitViewMode.basic.title == "Basic")
    #expect(ToolkitViewMode.advanced.title == "Advanced")
    #expect(ToolkitViewMode(rawValue: "unknown") == nil)
}
