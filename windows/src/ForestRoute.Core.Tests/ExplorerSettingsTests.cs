using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class ExplorerSettingsTests
{
    [Fact]
    public async Task ExclusionsPersistIncludingEmptyListAndDoNotOverwriteLastRoot()
    {
        using var fixture = new ScanFixture();
        var settings = new ExplorerSettings(fixture.Root);
        Assert.Equal(ScanExclusions.Defaults, await settings.LoadExclusionsAsync());
        await settings.SaveLastRootAsync(@"C:\scan");
        await settings.SaveExclusionsAsync([" *.tmp ", "SECRET", "secret", ""]);
        Assert.Equal(["*.tmp", "SECRET"], await new ExplorerSettings(fixture.Root).LoadExclusionsAsync());
        Assert.Equal(@"C:\scan", await settings.LoadLastRootAsync());
        await settings.SaveExclusionsAsync([]);
        Assert.Empty(await new ExplorerSettings(fixture.Root).LoadExclusionsAsync());
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "exclusions.json"), "[null]");
        Assert.Equal(ScanExclusions.Defaults, await settings.LoadExclusionsAsync());
    }

    [Fact]
    public async Task LastRootRoundTripsAndReplacesPreviousValue()
    {
        using var fixture = new ScanFixture();
        var settings = new ExplorerSettings(fixture.Root);
        Assert.Null(await settings.LoadLastRootAsync());
        await settings.SaveLastRootAsync(@"C:\folder with spaces\日本語");
        Assert.Equal(@"C:\folder with spaces\日本語", await new ExplorerSettings(fixture.Root).LoadLastRootAsync());
        await settings.SaveLastRootAsync(@"\\server\share\");
        Assert.Equal(@"\\server\share\", await settings.LoadLastRootAsync());
        Assert.False(File.Exists(Path.Combine(fixture.Root, "settings.json.tmp")));
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task InvalidOrMissingSettingsAllowStartup(string json)
    {
        using var fixture = new ScanFixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "settings.json"), json);
        Assert.Null(await new ExplorerSettings(fixture.Root).LoadLastRootAsync());
    }
}
