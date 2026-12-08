import CoreServices
import Testing
@testable import ForestRoute

@Test func eventCheckpointFallbackReasons() {
    let valid = ScanCheckpoint(eventID: 10, deviceUUID: "volume", volumeRelative: true)
    func reason(previous: ScanCheckpoint = valid, current: ScanCheckpoint = valid,
                root: String = "/Users/fixture") -> String? {
        guard let decision = FSEventChanges.checkpointFallback(previous: previous, current: current, root: root) else {
            return nil
        }
        if case .metadata = decision.changes {} else { Issue.record("Expected metadata fallback") }
        return decision.reason
    }
    #expect(reason() == nil)
    #expect(reason(root: "/") == "system_root")
    #expect(reason(current: .init(eventID: 0, deviceUUID: nil)) == "device_uuid_unavailable")
    #expect(reason(current: .init(eventID: 0, deviceUUID: "volume")) == "event_id_unavailable")
    #expect(reason(previous: .init(eventID: 0, deviceUUID: nil)) == "missing_cached_checkpoint")
    #expect(reason(previous: .init(eventID: 10, deviceUUID: "volume")) == "legacy_checkpoint")
    #expect(reason(previous: .init(eventID: 10, deviceUUID: "other", volumeRelative: true)) == "device_uuid_changed")
    #expect(reason(previous: .init(eventID: 11, deviceUUID: "volume", volumeRelative: true)) == "event_id_regressed")
}

@Test func eventHistoryRoutesChangesAndIgnoresCache() {
    let history = FSEventChanges.History()
    let root = "Users/fixture"
    #expect(history.decision(relativeRoot: root, ignoredPath: "cache").reason == "history_timeout")
    history.record(path: "/", flags: UInt32(kFSEventStreamEventFlagHistoryDone), id: 0)
    #expect(history.decision(relativeRoot: root, ignoredPath: "cache").reason == "no_changes")
    history.record(path: "/Users/fixture/a/b.txt", flags: UInt32(kFSEventStreamEventFlagItemModified), id: 11)
    history.record(path: "Users/fixture/a/c/", flags: UInt32(kFSEventStreamEventFlagItemIsDir), id: 11)
    history.record(path: "Users/fixture/cache/tree.scan", flags: UInt32(kFSEventStreamEventFlagItemIsHardlink), id: 11)
    let decision = history.decision(relativeRoot: root, ignoredPath: "cache")
    guard case .events(let routes) = decision.changes else {
        Issue.record("Expected event routes, got \(decision.reason)")
        return
    }
    #expect(!routes.relist)
    #expect(routes.children.count == 1)
    #expect(routes.children["a"]?.relist == true)
    #expect(routes.children["a"]?.children["c"]?.relist == true)
}

@Test func nestedMountUsesMetadataWithoutDiscardingEventRoutes() {
    let history = FSEventChanges.History()
    history.record(path: "/", flags: UInt32(kFSEventStreamEventFlagHistoryDone), id: 0)
    let decision = history.decision(relativeRoot: "Users/fixture", ignoredPath: nil,
                                    nestedPaths: [["cloud"]])
    #expect(decision.reason == "no_changes_with_nested_mounts")
    guard case .events(let routes) = decision.changes else { Issue.record("Expected event routes"); return }
    #expect(!routes.relist)
    #expect(routes.children.count == 1)
    #expect(routes.children["cloud"]?.probeMetadata == true)
}

private let fixtureRoot = "Users/fixture"

@Test(arguments: [
    (UInt32(kFSEventStreamEventFlagItemIsHardlink | kFSEventStreamEventFlagItemModified), false, false),
    (UInt32(kFSEventStreamEventFlagItemIsLastHardlink | kFSEventStreamEventFlagItemRemoved), false, false),
    (UInt32(kFSEventStreamEventFlagItemIsFile | kFSEventStreamEventFlagItemCreated), false, false),
    (UInt32(kFSEventStreamEventFlagItemIsSymlink | kFSEventStreamEventFlagItemRenamed), false, false),
    (UInt32(kFSEventStreamEventFlagItemIsDir | kFSEventStreamEventFlagItemRenamed), true, false),
    (UInt32(kFSEventStreamEventFlagMustScanSubDirs), false, true),
    (UInt32(kFSEventStreamEventFlagMount), false, true),
    (UInt32(kFSEventStreamEventFlagUnmount), false, true)
])
func itemEventsUseScopedRoutes(flags: UInt32, relistItem: Bool, rescanSubtree: Bool) {
    let history = FSEventChanges.History()
    history.record(path: fixtureRoot + "/parent/item", flags: flags, id: 11)
    history.record(path: "/", flags: UInt32(kFSEventStreamEventFlagHistoryDone), id: 0)
    let decision = history.decision(relativeRoot: fixtureRoot, ignoredPath: nil)
    guard case .events(let routes) = decision.changes else { Issue.record("Expected event routes"); return }
    #expect(decision.reason == "history_replayed")
    #expect(!routes.relist)
    #expect(Set(routes.children.keys) == ["parent"])
    let parent = routes.children["parent"]
    #expect(parent?.relist == true)
    let item = parent?.children["item"]
    #expect((item?.relist == true) == relistItem)
    #expect((item?.rescanSubtree == true) == rescanSubtree)
    #expect((item != nil) == (relistItem || rescanSubtree))
}

@Test(arguments: [
    (UInt32(kFSEventStreamEventFlagMustScanSubDirs), fixtureRoot, UInt64(11), "history_lost"),
    (UInt32(kFSEventStreamEventFlagMustScanSubDirs), "Users", UInt64(11), "history_lost"),
    (UInt32(kFSEventStreamEventFlagUserDropped), fixtureRoot + "/subdir", UInt64(11), "history_lost"),
    (UInt32(kFSEventStreamEventFlagKernelDropped), "/", UInt64(11), "history_lost"),
    (UInt32(kFSEventStreamEventFlagEventIdsWrapped), "/", UInt64(11), "history_lost"),
    (UInt32(kFSEventStreamEventFlagRootChanged), fixtureRoot, UInt64(0), "watch_root_changed"),
    (UInt32(kFSEventStreamEventFlagItemModified), fixtureRoot + "/file", UInt64(0), "event_id_unavailable"),
    (UInt32(kFSEventStreamEventFlagItemModified), fixtureRoot + "/file",
     UInt64(kFSEventStreamEventIdSinceNow), "event_id_unavailable")
])
func unreliableEventsUseMetadata(flags: UInt32, path: String, id: UInt64, reason: String) {
    let history = FSEventChanges.History()
    history.record(path: path, flags: flags, id: id)
    history.record(path: "/", flags: UInt32(kFSEventStreamEventFlagHistoryDone), id: 0)
    let decision = history.decision(relativeRoot: fixtureRoot, ignoredPath: nil)
    #expect(decision.reason == reason)
    guard case .metadata = decision.changes else { Issue.record("Expected metadata fallback"); return }
}

@Test func outsideEventsLeaveWatchedTreeAlone() {
    let history = FSEventChanges.History()
    history.record(path: "Users/fixture-other", flags: UInt32(kFSEventStreamEventFlagMustScanSubDirs), id: 11)
    history.record(path: "Users", flags: UInt32(kFSEventStreamEventFlagItemIsDir), id: 12)
    history.record(path: "/", flags: UInt32(kFSEventStreamEventFlagHistoryDone), id: 0)
    let decision = history.decision(relativeRoot: fixtureRoot, ignoredPath: nil)
    #expect(decision.reason == "no_changes")
}
