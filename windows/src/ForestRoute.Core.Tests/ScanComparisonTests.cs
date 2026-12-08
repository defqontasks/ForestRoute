using ForestRoute.Core.Comparison;
using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class ScanComparisonTests
{
    private static Task<SavedScanSnapshot> Fixture(string name) => ScanSnapshotStore.LoadAsync(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "Compare", name + ".frscan"));

    [Fact]
    public async Task TwoFixtureSnapshotsReportExactFilesFoldersAndGrowth()
    {
        var result = ScanComparison.Compare(await Fixture("before"), await Fixture("after"));
        Assert.Equal(277, result.BeforeBytes);
        Assert.Equal(321, result.AfterBytes);
        Assert.Equal(5, result.Added);
        Assert.Equal(4, result.Removed);
        Assert.Equal(3, result.Grown);
        Assert.Equal(0, result.UncertainEntries);
        Assert.Equal(12, result.Changes.Count);
        var grown = result.Changes.Where(row => row.Kind == ScanChangeKind.Grown).ToDictionary(row => row.RelativePath);
        Assert.Equal(80, grown[@"docs\grow.log"].DeltaBytes);
        Assert.Equal(10, grown["docs"].DeltaBytes); // Also accounts for the file that shrank.
        Assert.Equal(44, grown[""].DeltaBytes);
        Assert.DoesNotContain(result.Changes, row => row.RelativePath is @"docs\same.txt" or @"docs\shrink.bin" or "zero");
        Assert.Contains(result.Changes, row => row.RelativePath == "removed-empty" && row.Kind == ScanChangeKind.Removed && row.IsDirectory);
        Assert.Contains(result.Changes, row => row.RelativePath == "new-empty" && row.Kind == ScanChangeKind.Added && row.AfterBytes == 0);
        Assert.Contains(result.Changes, row => row.RelativePath == "swap" && row.Kind == ScanChangeKind.Removed && !row.IsDirectory);
        Assert.Contains(result.Changes, row => row.RelativePath == "swap" && row.Kind == ScanChangeKind.Added && row.IsDirectory);
        Assert.Equal("-30 B", result.Changes.Single(row => row.RelativePath == @"old\gone.bin").DeltaText);
    }

    [Fact]
    public async Task ReversingDirectionReversesAddedRemovedAndShowsPreviouslyShrunkenFile()
    {
        var result = ScanComparison.Compare(await Fixture("after"), await Fixture("before"));
        Assert.Equal(4, result.Added);
        Assert.Equal(5, result.Removed);
        var growth = Assert.Single(result.Changes, row => row.Kind == ScanChangeKind.Grown);
        Assert.Equal(@"docs\shrink.bin", growth.RelativePath);
        Assert.Equal(70, growth.DeltaBytes);
    }

    [Fact]
    public async Task MatchingIsCaseInsensitiveAndIndependentOfEntryOrder()
    {
        var before = await Fixture("before");
        var after = before with { Root = @"\\?\C:\FIXTURE\", Entries = before.Entries.Reverse()
            .Select(entry => entry with { RelativePath = entry.RelativePath.ToUpperInvariant() }).ToArray() };
        Assert.Empty(ScanComparison.Compare(before, after).Changes);
    }

    [Fact]
    public async Task DifferentRootsOrPoliciesAreRejectedButEquivalentPoliciesMatch()
    {
        var snapshot = await Fixture("before");
        Assert.Throws<InvalidDataException>(() => ScanComparison.Compare(snapshot, snapshot with { Root = @"C:\another" }));
        Assert.Throws<InvalidDataException>(() => ScanComparison.Compare(snapshot, snapshot with { SkipSystemDirectories = false }));
        Assert.Throws<InvalidDataException>(() => ScanComparison.Compare(snapshot, snapshot with { Exclusions = ["new"] }));
        Assert.Empty(ScanComparison.Compare(snapshot with { Exclusions = ["foo", "bar"] },
            snapshot with { Exclusions = ["BAR", "FOO", "foo"] }).Changes);
    }

    [Fact]
    public async Task UnreadableSubtreesDoNotManufactureAddedRemovedOrFolderGrowth()
    {
        var before = await Fixture("before");
        var after = before with { Entries = before.Entries.Where(entry => !entry.RelativePath.StartsWith("docs\\"))
            .Select(entry => entry.RelativePath == "docs" ? entry with { ChildrenKnown = false } : entry).ToArray() };
        var forward = ScanComparison.Compare(before, after);
        var reverse = ScanComparison.Compare(after, before);
        Assert.Empty(forward.Changes);
        Assert.Empty(reverse.Changes);
        Assert.Equal(5, forward.UncertainEntries); // Three files, their folder and the root total.
        Assert.Equal(5, reverse.UncertainEntries);
        Assert.Null(forward.AfterBytes);
    }

    [Fact]
    public async Task UnknownFileSizeIsNotZeroAndDoesNotHideKnownSiblingGrowth()
    {
        var before = await Fixture("before");
        var after = before with { Entries = before.Entries.Select(entry => entry.RelativePath switch
        {
            @"docs\same.txt" => entry with { LogicalBytes = null },
            @"docs\grow.log" => entry with { LogicalBytes = 120 },
            _ => entry,
        }).ToArray() };
        var result = ScanComparison.Compare(before, after);
        Assert.Equal(3, result.UncertainEntries);
        Assert.Equal(20, Assert.Single(result.Changes).DeltaBytes);
        Assert.Null(result.AfterBytes);
        var addedUnknown = before with { Entries = [.. before.Entries, new("unknown.bin", false, null, true)] };
        var row = Assert.Single(ScanComparison.Compare(before, addedUnknown).Changes);
        Assert.Equal(ScanChangeKind.Added, row.Kind);
        Assert.Null(row.DeltaBytes);
        Assert.Equal("Unknown", row.AfterText);
    }

    [Fact]
    public async Task RejectsMalformedEntriesAndUnsupportedVersion()
    {
        var valid = await Fixture("before");
        var invalid = new[]
        {
            valid with { Version = 999 }, valid with { Root = "relative" }, valid with { CapturedAtUtc = default },
            valid with { Entries = [] }, valid with { Entries = null! }, valid with { Exclusions = [null!] },
            valid with { Entries = [.. valid.Entries, valid.Entries[1] with { RelativePath = "DOCS" }] },
            valid with { Entries = [.. valid.Entries, new(@"..\escape", false, 1, true)] },
            valid with { Entries = [.. valid.Entries, new(@"missing\file", false, 1, true)] },
            valid with { Entries = [.. valid.Entries, new(@"swap\file", false, 1, true)] },
            valid with { Entries = [.. valid.Entries, new("negative", false, -1, true)] },
            valid with { Entries = [.. valid.Entries, new("folder-size", true, 10, true)] },
            valid with { Entries = [.. valid.Entries, null!] },
        };
        foreach (var snapshot in invalid)
            Assert.Throws<InvalidDataException>(() => ScanComparison.Compare(valid, snapshot));
    }

    [Fact]
    public async Task SizeOverflowAndCancellationAreReported()
    {
        var snapshot = await Fixture("before");
        var huge = snapshot with { Entries = [new("", true, 0, true), new("a", false, long.MaxValue, true), new("b", false, 1, true)] };
        Assert.Throws<InvalidDataException>(() => ScanComparison.Compare(huge, huge));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => ScanComparison.Compare(snapshot, snapshot, cancellation.Token));
    }

    [Fact]
    public async Task SaveReloadAndOverwritePreserveSnapshotsAndCancelledSavePreservesOriginal()
    {
        using var folder = new ScanFixture();
        string path = Path.Combine(folder.Root, "snapshot.frscan");
        var before = await Fixture("before");
        var after = await Fixture("after");
        await ScanSnapshotStore.SaveAsync(path, before);
        var reloaded = await ScanSnapshotStore.LoadAsync(path);
        Assert.Equal(before.CapturedAtUtc, reloaded.CapturedAtUtc);
        Assert.Equal(before.Entries, reloaded.Entries);
        Assert.Equal(before.Exclusions, reloaded.Exclusions);
        Assert.Empty(ScanComparison.Compare(before, reloaded).Changes);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ScanSnapshotStore.SaveAsync(path, after, cancelled.Token));
        Assert.Empty(ScanComparison.Compare(before, await ScanSnapshotStore.LoadAsync(path)).Changes);
        await ScanSnapshotStore.SaveAsync(path, after);
        Assert.Equal(12, ScanComparison.Compare(before, await ScanSnapshotStore.LoadAsync(path)).Changes.Count);
        Assert.Empty(Directory.GetFiles(folder.Root, "*.tmp"));
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"Version\":999}")]
    public async Task InvalidFilesAreRejectedWithoutTouchingScannedPaths(string json)
    {
        using var folder = new ScanFixture();
        string path = Path.Combine(folder.Root, "bad.frscan");
        await File.WriteAllTextAsync(path, json);
        await Assert.ThrowsAsync<InvalidDataException>(() => ScanSnapshotStore.LoadAsync(path));
    }

    [WindowsFact]
    public async Task CompletedCaptureUsesAllNodesAndKeepsPriorSnapshotsAcrossScans()
    {
        var fs = new SyntheticFileSystem();
        fs.Directories[SyntheticFileSystem.Root] = [SyntheticFileSystem.Directory("nested")];
        fs.Directories[Path.Combine(SyntheticFileSystem.Root, "nested")] = [SyntheticFileSystem.File("one.bin", 100)];
        await using var controller = new ExplorerController(_ => Task.CompletedTask, new DirectoryScanner(fs));
        Assert.Null(await controller.GetComparisonSnapshotAsync(controller.Generation));
        await controller.StartAsync(SyntheticFileSystem.Root, new() { Exclusions = ["ignored"] });
        long generation = controller.Generation;
        controller.Search("no matches");
        var before = await controller.GetComparisonSnapshotAsync(generation);
        Assert.NotNull(before);
        Assert.Equal(3, before.Entries.Count);
        Assert.Equal(new[] { "ignored" }, before.Exclusions);
        fs.Directories[Path.Combine(SyntheticFileSystem.Root, "nested")] = [SyntheticFileSystem.File("one.bin", 150)];
        await controller.StartAsync(SyntheticFileSystem.Root, new() { Exclusions = ["ignored"] });
        var after = await controller.GetComparisonSnapshotAsync(controller.Generation);
        Assert.NotNull(after);
        Assert.Equal(3, ScanComparison.Compare(before, after).Grown);
        Assert.Equal(100, before.Entries.Single(entry => !entry.IsDirectory).LogicalBytes);
        Assert.Null(await controller.GetComparisonSnapshotAsync(generation));
        await controller.DisposeAsync();
        Assert.Null(await controller.GetComparisonSnapshotAsync(controller.Generation));
    }

    [WindowsFact]
    public async Task RunningCancelledAndFailedScansCannotBecomeSnapshots()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IEnumerable<FileEntry> Wait(CancellationToken token)
        {
            entered.TrySetResult();
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
            token.ThrowIfCancellationRequested();
            yield break;
        }
        var fs = new SyntheticFileSystem { EnumerateOverride = (_, token) => Wait(token) };
        await using var controller = new ExplorerController(_ => Task.CompletedTask, new DirectoryScanner(fs));
        var scan = controller.StartAsync(SyntheticFileSystem.Root);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(await controller.GetComparisonSnapshotAsync(controller.Generation));
        controller.Cancel();
        await scan;
        Assert.Null(await controller.GetComparisonSnapshotAsync(controller.Generation));
        await controller.StartAsync("");
        Assert.Null(await controller.GetComparisonSnapshotAsync(controller.Generation));
    }

    [HardLinkFact]
    public async Task NativeScanSaveReloadComparisonCountsNamesWithoutHardLinkOrderNoise()
    {
        using var fixture = new ScanFixture();
        string file = fixture.File("file.bin", 100);
        fixture.HardLink("alias.bin", file);
        await using var controller = new ExplorerController(_ => Task.CompletedTask);
        await controller.StartAsync(fixture.Root);
        var before = await controller.GetComparisonSnapshotAsync(controller.Generation);
        Assert.NotNull(before);
        Assert.Equal(200, ScanComparison.Compare(before, before).BeforeBytes);
        fixture.File("file.bin", 150);
        fixture.File("added.bin", 20);
        await controller.StartAsync(fixture.Root, new() { ForceFullRescan = true });
        var after = await controller.GetComparisonSnapshotAsync(controller.Generation);
        Assert.NotNull(after);
        string path = Path.Combine(fixture.Root, "saved.frscan");
        await ScanSnapshotStore.SaveAsync(path, before);
        var result = ScanComparison.Compare(await ScanSnapshotStore.LoadAsync(path), after);
        Assert.Equal(320, result.AfterBytes);
        Assert.Equal(1, result.Added);
        Assert.Equal(3, result.Grown);
    }

    [Fact]
    public async Task LargeSnapshotRetainsAllChangesInDeterministicOrder()
    {
        var template = await Fixture("before");
        var before = template with { Entries = [new("", true, 0, true)] };
        var after = before with { Entries = [.. before.Entries, .. Enumerable.Range(0, 15000)
            .Select(i => new SavedScanEntry($"file-{i:D5}.bin", false, i, true))] };
        var result = ScanComparison.Compare(before, after);
        Assert.Equal(15000, result.Added);
        Assert.Equal(1, result.Grown);
        Assert.Equal("file-14999.bin", result.Changes[0].RelativePath);
        Assert.Equal("file-00000.bin", result.Changes[14999].RelativePath);
        Assert.Equal(112492500, result.AfterBytes);
    }
}
