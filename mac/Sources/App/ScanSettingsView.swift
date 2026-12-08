import SwiftUI

struct ScanSettingsView: View {
    @AppStorage(ScanExclusions.datalessKey) private var skipDataless = false
    @AppStorage(ScanExclusions.snapshotsKey) private var skipSnapshots = false
    @AppStorage(ScanExclusions.globsEnabledKey) private var enableGlobs = false
    @AppStorage(ScanExclusions.globsKey) private var globs = ScanExclusions.exampleGlobs
    @AppStorage(ScanExclusions.cloudStorageKey) private var excludeCloudStorage = true
    @AppStorage(ScanExclusions.iCloudDriveKey) private var excludeICloudDrive = true
    @AppStorage(ScanExclusions.dropboxKey) private var excludeDropbox = true
    @AppStorage(ScanExclusions.googleDriveKey) private var excludeGoogleDrive = true
    @AppStorage(ScanExclusions.oneDriveKey) private var excludeOneDrive = true
    @AppStorage(ScanExclusions.boxKey) private var excludeBox = true
    @AppStorage(ScanExclusions.otherFileProvidersKey) private var excludeOtherFileProviders = true
    @AppStorage(ScanExclusions.legacyCloudLocationsKey) private var excludeLegacyCloudLocations = true

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Scan Exclusions")
                .font(ForestTheme.heading)
                .accessibilityAddTraits(.isHeader)
            VStack(alignment: .leading, spacing: 12) {
                Toggle("Skip iCloud placeholders and dataless items", isOn: $skipDataless)
                Toggle("Skip Time Machine local snapshots", isOn: $skipSnapshots)
                Divider()
                Toggle("Exclude cloud storage from scans", isOn: $excludeCloudStorage)
                VStack(alignment: .leading, spacing: 8) {
                    Toggle("iCloud Drive", isOn: $excludeICloudDrive)
                    Toggle("Dropbox", isOn: $excludeDropbox)
                    Toggle("Google Drive", isOn: $excludeGoogleDrive)
                    Toggle("OneDrive", isOn: $excludeOneDrive)
                    Toggle("Box File Provider", isOn: $excludeBox)
                    Toggle("Other File Provider folders", isOn: $excludeOtherFileProviders)
                    Toggle("Legacy home folders", isOn: $excludeLegacyCloudLocations)
                }.padding(.leading, 18).disabled(!excludeCloudStorage)
                Text("Cloud folders and online-only files are never opened or downloaded during a scan.")
                    .font(ForestTheme.caption).foregroundStyle(ForestTheme.muted)
                Toggle("Exclude directories by name or glob", isOn: $enableGlobs)
                TextEditor(text: $globs)
                    .font(ForestTheme.body.monospaced())
                    .scrollContentBackground(.hidden)
                    .frame(height: 100)
                    .forestControl()
                    .disabled(!enableGlobs)
                    .accessibilityLabel("Directory exclusion patterns")
                Text("One pattern per line. Patterns match directory names. Changes apply on the next scan.")
                    .font(ForestTheme.caption)
                    .foregroundStyle(ForestTheme.muted)
            }
            .padding(16)
            .forestCard()
        }
        .padding(ForestTheme.pageInset)
        .frame(width: 460)
        .background(ForestTheme.window)
        .forestAppearance()
    }
}
