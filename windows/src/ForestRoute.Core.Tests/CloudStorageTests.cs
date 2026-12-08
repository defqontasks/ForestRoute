using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class CloudStorageTests
{
    private const string Home = @"C:\fixture";
    private static string[] Rules(CloudStorageExclusions providers) => providers.GetRules(Home, _ => null);

    [Fact]
    public void DefaultsExcludeExactlyTheFourSupportedProvidersAndMasterSetsAll()
    {
        var defaults = new ScanExclusionSettings();
        Assert.True(defaults.CloudStorage.AllExcluded);
        Assert.Equal(new CloudStorageExclusions(), CloudStorageExclusions.SetAll(true));
        Assert.Empty(Rules(CloudStorageExclusions.SetAll(false)));
        Assert.Equal(ScanExclusions.Defaults, defaults.Rules);
        foreach (string folder in new[] { "OneDrive", "OneDrive - Company", "iCloudDrive", @"Pictures\iCloud Photos", "Dropbox", "Dropbox (Company)", "Google Drive" })
        {
            Assert.True(ScanExclusions.Matches(Path.Combine(Home, folder), Home, Rules(defaults.CloudStorage)));
            Assert.True(ScanExclusions.Matches(Path.Combine(Home, folder, "child", "file"), Home, Rules(defaults.CloudStorage)));
        }
        foreach (string folder in new[] { "Box", "Other Cloud", "OneDriveBackup", "Dropbox-old", "Google Drive-old", @"projects\OneDrive", @"projects\Dropbox" })
            Assert.False(ScanExclusions.Matches(Path.Combine(Home, folder), Home, Rules(defaults.CloudStorage)));
        Assert.False(ScanExclusions.Matches(@"C:\fixture-other\OneDrive", Home, Rules(defaults.CloudStorage)));
    }

    [Theory]
    [InlineData("OneDrive")]
    [InlineData("iCloudDrive")]
    [InlineData("Dropbox")]
    [InlineData("Google Drive")]
    public async Task EachProviderCanBeIncludedWhileOtherRootsAndNameGlobsStayExcluded(string included)
    {
        var providers = new CloudStorageExclusions
        {
            OneDrive = included != "OneDrive", ICloud = included != "iCloudDrive",
            Dropbox = included != "Dropbox", GoogleDrive = included != "Google Drive",
        };
        Assert.False(providers.AllExcluded);
        var fs = new SyntheticFileSystem
        {
            MetadataOverride = (path, entry) =>
            {
                Assert.False(ScanExclusions.Matches(path, Home, Rules(providers)));
                return new(entry.IsDirectory ? 0 : 4096, new(1, (ulong)path.Length, 0));
            },
        };
        string[] names = ["OneDrive", "iCloudDrive", "Dropbox", "Google Drive"];
        fs.Directories[Home] = names.Select(SyntheticFileSystem.Directory)
            .Concat([SyntheticFileSystem.File("ignore.tmp"), SyntheticFileSystem.Directory("secret")]).ToArray();
        foreach (string name in names)
            fs.Directories[Path.Combine(Home, name)] = [SyntheticFileSystem.File("resident.txt")];
        fs.Directories[Path.Combine(Home, "secret")] = [SyntheticFileSystem.File("hidden")];
        await using var scan = new DirectoryScanner(fs).StartScan(Home,
            new() { Exclusions = Rules(providers).Concat(["*.tmp", "secret"]).ToArray() });
        var result = await ScanResults.Read(scan);
        Assert.Equal(ScanState.Completed, result.Totals.State);
        Assert.Equal(4096, result.Totals.AllocatedBytes);
        Assert.Equal(3, result.Totals.Nodes);
        Assert.Contains(result.Nodes.Values, node => node.Name == included);
    }

    [Fact]
    public void OneDriveEnvironmentRootsAreAbsoluteDeduplicatedAndProviderScoped()
    {
        string? EnvironmentValue(string name) => name switch
        { "OneDrive" => @"D:\Synced", "OneDriveConsumer" => @"D:\Synced\", "OneDriveCommercial" => @"E:\Work", _ => null };
        var rules = new CloudStorageExclusions().GetRules(Home, EnvironmentValue);
        Assert.Single(rules, rule => rule == @"D:\Synced");
        Assert.True(ScanExclusions.Matches(@"d:\synced\child", Home, rules));
        Assert.True(ScanExclusions.Matches(@"E:\Work\child", Home, rules));
        Assert.False(ScanExclusions.Matches(@"D:\Synced-other", Home, rules));
        Assert.DoesNotContain(@"D:\Synced", (new CloudStorageExclusions { OneDrive = false }).GetRules(Home, EnvironmentValue));
        Assert.DoesNotContain("relative", new CloudStorageExclusions().GetRules(Home, _ => "relative"));
        Assert.Equal(Rules(new()), new CloudStorageExclusions().GetRules(Home, _ => @"C:\bad*"));
        Assert.Empty(new CloudStorageExclusions().GetRules("", _ => null));
    }

    [Theory]
    [InlineData(@"C:\fixture\OneDrive\child")]
    [InlineData(@"C:\fixture\Dropbox (Company)\child")]
    [InlineData(@"\\?\C:\fixture\OneDrive\child")]
    public async Task DirectScanOfExcludedRootOrDescendantDoesNotReadMetadataOrEnumerate(string root)
    {
        var fs = new SyntheticFileSystem
        {
            MetadataOverride = (_, _) => throw new InvalidOperationException("Excluded root metadata must not be read."),
            EnumerateOverride = (_, _) => throw new InvalidOperationException("Excluded root must not be enumerated."),
        };
        await using var scan = new DirectoryScanner(fs).StartScan(root, new() { Exclusions = Rules(new()) });
        var result = await ScanResults.Read(scan);
        Assert.Equal(ScanState.Completed, result.Totals.State);
        Assert.Empty(result.Nodes);
    }

    [Fact]
    public void AbsoluteAndExtendedUncExclusionsAreEquivalent()
    {
        Assert.True(ScanExclusions.Matches(@"\\?\UNC\server\share\cloud\child", @"\\?\UNC\server\share", [@"\\server\share\cloud"]));
        Assert.True(ScanExclusions.Matches(@"C:\fixture\OneDrive\file", Home, [@"\\?\C:\fixture\OneDrive"]));
    }

    [Fact]
    public async Task LegacyRulesMigrateWithCloudOnAndAllSettingsRoundTripTogether()
    {
        using var fixture = new ScanFixture();
        var settings = new ExplorerSettings(fixture.Root);
        Assert.True((await settings.LoadScanExclusionsAsync()).CloudStorage.AllExcluded);
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "exclusions.json"), "[\"*.tmp\",\"secret\"]");
        var migrated = await settings.LoadScanExclusionsAsync();
        Assert.True(migrated.CloudStorage.AllExcluded);
        Assert.Equal(["*.tmp", "secret"], migrated.Rules);
        await settings.SaveLastRootAsync(Home);
        foreach (var cloud in new[] { CloudStorageExclusions.SetAll(false), new CloudStorageExclusions { Dropbox = false }, new() })
        {
            await settings.SaveScanExclusionsAsync(migrated with { CloudStorage = cloud });
            var loaded = await new ExplorerSettings(fixture.Root).LoadScanExclusionsAsync();
            Assert.Equal(cloud, loaded.CloudStorage);
            Assert.Equal(migrated.Rules, loaded.Rules);
            Assert.Equal(Home, await settings.LoadLastRootAsync());
        }
        await settings.SaveScanExclusionsAsync(new() { Rules = [], CloudStorage = CloudStorageExclusions.SetAll(false) });
        Assert.Empty((await settings.LoadScanExclusionsAsync()).GetScanRules());
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.tmp"));
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[null]")]
    [InlineData("{\"Rules\":null}")]
    [InlineData("{\"CloudStorage\":null}")]
    [InlineData("{\"CloudStorage\":{\"OneDrive\":\"no\"}}")]
    public async Task MissingOrInvalidSettingsKeepSafeDefaults(string json)
    {
        using var fixture = new ScanFixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "exclusions.json"), json);
        var loaded = await new ExplorerSettings(fixture.Root).LoadScanExclusionsAsync();
        Assert.True(loaded.CloudStorage.AllExcluded);
        Assert.Equal(ScanExclusions.Defaults.Order(StringComparer.OrdinalIgnoreCase), loaded.Rules.Order(StringComparer.OrdinalIgnoreCase));
    }
}
