using ForestRoute.Core.Chrome;
using ForestRoute.Core.Exploration;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class ChromePreferencesTests
{
    [Fact]
    public async Task ExpansionAndIndependentModesSurviveRestartWithoutChangingScannerSettings()
    {
        using var fixture = new ScanFixture();
        var scanner = new ExplorerSettings(fixture.Root);
        await scanner.SaveLastRootAsync(@"C:\existing-scan");
        await scanner.SaveExclusionsAsync(["excluded"]);
        var preferences = new ChromePreferences(fixture.Root);
        Assert.True(preferences.DiskCleanerExpanded);
        Assert.False(preferences.IsAdvanced("disk-usage"));
        preferences.SetAdvanced("disk-usage", true);
        preferences.SetAdvanced("system-health", true);
        preferences.SetAdvanced("privacy", false);
        preferences.SetDiskCleanerExpanded(false);

        var reopened = new ChromePreferences(fixture.Root);
        Assert.False(reopened.DiskCleanerExpanded);
        Assert.True(reopened.IsAdvanced("disk-usage"));
        Assert.True(reopened.IsAdvanced("system-health"));
        Assert.False(reopened.IsAdvanced("privacy"));
        Assert.False(reopened.IsAdvanced("startup-apps"));
        reopened.SetAdvanced("disk-usage", false);
        reopened.SetDiskCleanerExpanded(true);
        var again = new ChromePreferences(fixture.Root);
        Assert.True(again.DiskCleanerExpanded);
        Assert.False(again.IsAdvanced("disk-usage"));
        Assert.True(again.IsAdvanced("system-health"));
        Assert.Equal(@"C:\existing-scan", await scanner.LoadLastRootAsync());
        Assert.Equal(["excluded"], await scanner.LoadExclusionsAsync());
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.tmp"));
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"AdvancedSections\":null}")]
    [InlineData("{\"AdvancedSections\":{\"privacy\":\"invalid\"}}")]
    public void InvalidPreferencesFallBackToExpandedAndBasic(string json)
    {
        using var fixture = new ScanFixture();
        File.WriteAllText(Path.Combine(fixture.Root, "chrome.json"), json);
        var preferences = new ChromePreferences(fixture.Root);
        Assert.True(preferences.DiskCleanerExpanded);
        Assert.False(preferences.IsAdvanced("privacy"));
    }

    [Fact]
    public void UnwritablePreferencesStillAllowSessionChanges()
    {
        using var fixture = new ScanFixture();
        string file = Path.Combine(fixture.Root, "not-a-directory");
        File.WriteAllText(file, "fixture");
        var preferences = new ChromePreferences(file);
        preferences.SetAdvanced("privacy", true);
        preferences.SetDiskCleanerExpanded(false);
        Assert.True(preferences.IsAdvanced("privacy"));
        Assert.False(preferences.DiskCleanerExpanded);
        Assert.False(preferences.LastSaveSucceeded);
    }

    [Theory]
    [InlineData(true, 0, true)]
    [InlineData(true, 1, true)]
    [InlineData(true, 2, true)]
    [InlineData(true, 4, true)]
    [InlineData(true, 8, true)]
    [InlineData(true, 9, true)]
    [InlineData(true, 128, false)]
    [InlineData(true, 136, false)]
    [InlineData(true, 255, false)]
    [InlineData(false, 0, false)]
    [InlineData(false, 1, false)]
    public void BatteryRowRequiresAnAffirmativeWindowsReading(bool success, byte flag, bool expected) =>
        Assert.Equal(expected, BatteryPresence.IsPresent(success, flag));
}
