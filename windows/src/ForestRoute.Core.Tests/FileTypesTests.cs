using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class FileTypesTests
{
    private static ScanNode File(long id, string name, long logical = 10, long? allocated = 4096) =>
        new(id, 1, @"C:\root\" + name, Path.GetFileName(name), NodeFlags.None,
            0, null, null, logical, logical, allocated, null, SkipReason.None, null);

    private static void Add(ExplorerTree tree, ScanNode node) =>
        tree.Apply(new(node.Id, ScanUpdateKind.Node, ScanSnapshot.Empty, node));

    private static ExplorerTree Tree()
    {
        var tree = new ExplorerTree();
        tree.Reset(@"C:\root");
        Add(tree, File(1, "root", 0, 0) with { ParentId = null, Flags = NodeFlags.Directory });
        return tree;
    }

    [Fact]
    public void AggregatesCaseInsensitiveExtensionsAcrossDirectoriesWithSeparateLogicalAndDiskTotals()
    {
        var index = new FileTypesIndex();
        index.Update(File(2, "folder.with.dots\\first.TxT", 5_000_000_000, 4096));
        index.Update(File(3, "other\\second.TXT", 100, 0));
        index.Update(File(4, "image.png", 200, 8192));
        var text = index.Query()[0];
        Assert.Equal(".txt", text.Extension);
        Assert.Equal("Text document", text.TypeName);
        Assert.Equal(2, text.Count);
        Assert.Equal(5_000_000_100, text.LogicalBytes);
        Assert.Equal(4096, text.AllocatedBytes);
        Assert.Equal(2, index.Count);
        Assert.Equal(2, text.Examples.Count);
    }

    [Theory]
    [InlineData("README", "", "File without extension")]
    [InlineData(".gitignore", "", "File without extension")]
    [InlineData("trailing.", "", "File without extension")]
    [InlineData(".config.JSON", ".json", "Structured data")]
    [InlineData("archive.tar.GZ", ".gz", "Archive")]
    [InlineData("photo.JpEg", ".jpeg", "JPEG image")]
    [InlineData("custom.weird", ".weird", "WEIRD file")]
    public void MapsFinalSuffixWithExplicitNoExtensionAndUnknownTypeFallback(string name, string extension, string type)
    {
        var index = new FileTypesIndex();
        index.Update(File(2, name, 0, 0));
        var row = Assert.Single(index.Query());
        Assert.Equal(extension, row.Extension);
        Assert.Equal(type, row.TypeName);
        Assert.Equal(1, row.Count);
        Assert.Equal(0, row.LogicalBytes);
        Assert.Equal(0, row.AllocatedBytes);
    }

    [Fact]
    public void CountsHardLinkNamesButUsesScannerByteContributionsEvenAcrossExtensions()
    {
        var index = new FileTypesIndex();
        var owner = File(2, "owner.bin", 1000, 8192) with { Identity = new(7, 8, 9), Flags = NodeFlags.HardLink };
        var alias = File(3, "alias.txt", 1000, 0) with
        { Identity = owner.Identity, Flags = NodeFlags.HardLink | NodeFlags.DuplicateHardLink, CountedLogicalSize = 0, HardLinkToNodeId = 2 };
        index.Update(alias); // Arrival order does not change the scanner's owner.
        index.Update(owner);
        index.Update(alias with { Id = 4, Path = @"C:\root\other.bin", Name = "other.bin" });
        var rows = index.Query();
        Assert.Equal(3, rows.Sum(row => row.Count));
        Assert.Equal(1000, rows.Sum(row => row.LogicalBytes));
        Assert.Equal(8192, rows.Sum(row => row.AllocatedBytes));
        var text = rows.Single(row => row.Extension == ".txt");
        Assert.Equal(0, text.LogicalBytes);
        Assert.Equal(0, text.AllocatedBytes);
        Assert.Equal(1000, Assert.Single(text.Examples).LogicalBytes);
        Assert.Equal("Counted at first name", text.Examples[0].AllocatedText);
        Assert.Equal(2, rows.Single(row => row.Extension == ".bin").Count);
    }

    [Fact]
    public void UnknownAllocationIsExplicitAndZeroAllocationForCloudFilesStaysKnown()
    {
        var index = new FileTypesIndex();
        index.Update(File(2, "unknown.txt", 100, null) with { Flags = NodeFlags.SizeUnknown });
        index.Update(File(3, "known.txt", 200, 4096));
        index.Update(File(4, "cloud.txt", 300, 0) with { Flags = NodeFlags.CloudPlaceholder | NodeFlags.OnlineOnly });
        var row = Assert.Single(index.Query());
        Assert.Equal(3, row.Count);
        Assert.Equal(600, row.LogicalBytes);
        Assert.Equal(4096, row.AllocatedBytes);
        Assert.Equal(1, row.UnknownSizes);
        Assert.EndsWith(" + ?", row.AllocatedText);
        Assert.Equal("Unknown", row.Examples[0].AllocatedText);
        Assert.Equal("0 B", row.Examples[2].AllocatedText);
    }

    [Fact]
    public void DirectoriesAndSkippedEntriesDoNotContribute()
    {
        var index = new FileTypesIndex();
        index.Update(File(1, "folder.txt") with { Flags = NodeFlags.Directory });
        foreach (var reason in Enum.GetValues<SkipReason>().Where(reason => reason != SkipReason.None))
            index.Update(File((int)reason + 2, $"skip{reason}.txt") with { SkipReason = reason });
        Assert.Empty(index.Query());
        Assert.Equal(0, index.Count);
    }

    [Fact]
    public void UpsertsReplaceSumsExamplesUnknownCountsAndExtensionsWithoutMutatingOldFrames()
    {
        var tree = Tree();
        var first = File(2, "old.txt", 10, null);
        Add(tree, first);
        var before = Assert.Single(tree.Frame().FileTypes);
        var replacement = first with { Path = @"\\?\C:\root\new.bin", Name = "new.bin", LogicalSize = 100,
            CountedLogicalSize = 100, AllocatedSize = 4096 };
        Add(tree, replacement);
        Add(tree, replacement); // Repeated metadata/error upserts must not double count.
        var after = Assert.Single(tree.Frame().FileTypes);
        Assert.Equal(".bin", after.Extension);
        Assert.Equal(1, after.Count);
        Assert.Equal(100, after.LogicalBytes);
        Assert.Equal(4096, after.AllocatedBytes);
        Assert.Equal(0, after.UnknownSizes);
        Assert.Equal(@"C:\root\new.bin", Assert.Single(after.Examples).Path);
        Assert.Equal(".txt", before.Extension);
        Assert.Equal(10, before.LogicalBytes);
        Assert.Equal(1, before.UnknownSizes);
        Assert.Equal(@"C:\root\old.txt", before.Examples[0].Path);
        Add(tree, replacement with { SkipReason = SkipReason.Unreadable });
        Assert.Empty(tree.Frame().FileTypes);
        Assert.Equal(0, tree.Frame().TotalFileTypes);
    }

    [Theory]
    [InlineData(FileTypeSort.Extension, ".bin", ".zip")]
    [InlineData(FileTypeSort.TypeName, ".zip", ".txt")]
    [InlineData(FileTypeSort.Count, ".txt", ".bin")]
    [InlineData(FileTypeSort.LogicalSize, ".bin", ".txt")]
    [InlineData(FileTypeSort.SizeOnDisk, ".txt", ".zip")]
    public void SortsEveryColumnInBothDirectionsWithStableExtensionTies(FileTypeSort sort, string first, string last)
    {
        var index = new FileTypesIndex();
        index.Update(File(2, "one.txt", 30, 0));
        index.Update(File(3, "two.bin", 1, 10));
        index.Update(File(4, "three.bin", 1, 10));
        index.Update(File(5, "four.zip", 10, 100));
        Assert.Equal(first, index.Query(sort: sort, descending: false)[0].Extension);
        Assert.Equal(last, index.Query(sort: sort, descending: false)[^1].Extension);
        var descending = index.Query(sort: sort, descending: true);
        if (sort == FileTypeSort.Count)
            Assert.Equal(new[] { ".bin", ".txt", ".zip" }, descending.Select(row => row.Extension));
        else
        {
            Assert.Equal(last, descending[0].Extension);
            Assert.Equal(first, descending[^1].Extension);
        }
    }

    [Fact]
    public void FiltersExtensionOrFriendlyNameWithoutChangingTotalsAndHandlesNoMatches()
    {
        var index = new FileTypesIndex();
        index.Update(File(2, "a.txt"));
        index.Update(File(3, "b.txt"));
        index.Update(File(4, "c.png"));
        index.Update(File(5, "README"));
        Assert.Equal(2, Assert.Single(index.Query("  .TXT  ")).Count);
        Assert.Equal(".png", Assert.Single(index.Query("IMAGE")).Extension);
        Assert.Equal("", Assert.Single(index.Query("no extension")).Extension);
        Assert.Empty(index.Query("missing"));
        Assert.Equal(3, index.Count);
        Assert.Equal(3, index.Query(" ").Count);
    }

    [Fact]
    public void ExamplesAreBoundedAndReplenishedWhenAnExampleIsRemoved()
    {
        var tree = Tree();
        for (int i = 2; i < 102; i++) Add(tree, File(i, $"file{i}.txt"));
        var before = Assert.Single(tree.Frame().FileTypes);
        Assert.Equal(100, before.Count);
        Assert.Equal(FileTypesIndex.ExampleLimit, before.Examples.Count);
        Add(tree, File(2, "file2.txt") with { SkipReason = SkipReason.Unreadable });
        var after = Assert.Single(tree.Frame().FileTypes);
        Assert.Equal(99, after.Count);
        Assert.Equal(FileTypesIndex.ExampleLimit, after.Examples.Count);
        Assert.DoesNotContain(after.Examples, file => file.Path.EndsWith("\\file2.txt"));
        Assert.EndsWith("\\file22.txt", after.Examples[^1].Path);
        Assert.EndsWith("\\file2.txt", before.Examples[0].Path);
    }

    [Theory]
    [InlineData(ScanState.Completed)]
    [InlineData(ScanState.Cancelled)]
    [InlineData(ScanState.Failed)]
    public void LiveAndLatestTypesIgnoreDiskUsageViewAndResetClearsOldScan(ScanState state)
    {
        var tree = Tree();
        Add(tree, File(2, "branch", 0, 0) with { Flags = NodeFlags.Directory });
        Add(tree, File(3, "branch\\one.txt") with { ParentId = 2 });
        Add(tree, File(4, "two.png"));
        tree.Search("no matches");
        tree.SortSize(false);
        tree.SetSizeDisplay(true);
        tree.SetLargestFilesLimit(1);
        Assert.Equal(2, tree.Frame().FileTypes.Count);
        tree.SetFileTypesView("text", FileTypeSort.Count, false);
        Assert.Equal(1, Assert.Single(tree.Frame().FileTypes).Count);
        tree.Apply(new(5, ScanUpdateKind.Completed, ScanSnapshot.Empty with { State = state }));
        Assert.Single(tree.Frame().FileTypes);
        Assert.Equal(2, tree.Frame().TotalFileTypes);
        tree.Reset(@"D:\next");
        Assert.Empty(tree.Frame().FileTypes);
        Assert.Equal(0, tree.Frame().TotalFileTypes);
        Assert.Equal("text", tree.Frame().FileTypesFilter);
    }

    [Fact]
    public void NewTreeHasNoScanOrTypes()
    {
        var frame = new ExplorerTree().Frame();
        Assert.Equal(ExplorerState.Empty, frame.State);
        Assert.Empty(frame.FileTypes);
        Assert.Equal(0, frame.TotalFileTypes);
    }
}
