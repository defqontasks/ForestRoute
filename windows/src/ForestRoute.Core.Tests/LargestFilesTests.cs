using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class LargestFilesTests
{
    private static ScanNode File(long id, string name, long size, FileIdentity? identity = null,
        NodeFlags flags = NodeFlags.None) => new(id, 1, @"C:\root\" + name, name, flags,
            0, null, identity, size, flags.HasFlag(NodeFlags.DuplicateHardLink) ? 0 : size,
            flags.HasFlag(NodeFlags.DuplicateHardLink) ? 0 : 4096, null, SkipReason.None, null);

    private static void Add(ExplorerTree tree, ScanNode node) =>
        tree.Apply(new(node.Id, ScanUpdateKind.Node, ScanSnapshot.Empty, node));

    private static ExplorerTree Tree()
    {
        var tree = new ExplorerTree();
        tree.Reset(@"C:\root");
        Add(tree, File(1, "root", 0) with { Path = @"C:\root", ParentId = null, Flags = NodeFlags.Directory, AllocatedSize = 0 });
        return tree;
    }

    [Fact]
    public void RanksLogicalSizeAcrossCollapsedFoldersAndDefaultsToOneHundred()
    {
        var tree = Tree();
        Add(tree, File(2, "branch", 0) with { Flags = NodeFlags.Directory, AllocatedSize = 0 });
        for (int id = 3; id <= 152; id++)
            Add(tree, File(id, $"branch\\file{id}.bin", id) with { ParentId = 2, AllocatedSize = 153 - id });
        tree.Search("no matches");
        tree.SetSizeDisplay(true);
        tree.SortSize(false);
        var frame = tree.Frame();
        Assert.Empty(frame.Rows);
        Assert.Equal(100, frame.LargestFilesLimit);
        Assert.Equal(Enumerable.Range(53, 100).Reverse().Select(id => (long)id), frame.LargestFiles.Select(row => row.Id));
        tree.SetLargestFilesLimit(3);
        Assert.Equal(new long[] { 152, 151, 150 }, tree.Frame().LargestFiles.Select(row => row.Id));
        tree.SetLargestFilesLimit(10000);
        Assert.Equal(150, tree.Frame().LargestFiles.Count);
    }

    [Fact]
    public void CollapsesFullFileIdentityBeforeTakingLimitAndPrefersAllocatedOwner()
    {
        var index = new LargestFilesIndex();
        var identity = new FileIdentity(7, 8, 9);
        var owner = File(2, "z-owner.bin", 1000, identity) with { AllocatedSize = 8192 };
        index.Update(File(3, "a-alias.bin", 1000, identity, NodeFlags.DuplicateHardLink));
        index.Update(File(4, "b-alias.bin", 1000, identity, NodeFlags.DuplicateHardLink));
        index.Update(owner);
        index.Update(File(5, "smaller.bin", 500, new(7, 10, 9)));
        var rows = index.Top(2);
        Assert.Equal(new long[] { 2, 5 }, rows.Select(row => row.Id));
        Assert.Equal(1000, rows[0].LogicalBytes);
        Assert.Equal(8192, rows[0].AllocatedBytes);
    }

    [Fact]
    public void VolumeHighBitsAndMissingIdsDoNotCauseFalseCollapsing()
    {
        var index = new LargestFilesIndex();
        index.Update(File(2, "one", 10, new(1, 2, 3)));
        index.Update(File(3, "other-volume", 10, new(2, 2, 3)));
        index.Update(File(4, "other-high-bits", 10, new(1, 2, 4)));
        index.Update(File(5, "unknown-one", 10));
        index.Update(File(6, "unknown-two", 10));
        Assert.Equal(5, index.Top(100).Count);
    }

    [Fact]
    public void EqualSizesHaveStablePathOrderRegardlessOfArrivalAndSupportLargeSizes()
    {
        ScanNode[] files = [File(2, "b.bin", long.MaxValue), File(3, "A.bin", long.MaxValue), File(4, "a.bin", long.MaxValue), File(5, "empty", 0)];
        var forward = new LargestFilesIndex();
        var reverse = new LargestFilesIndex();
        foreach (var file in files) forward.Update(file);
        foreach (var file in files.Reverse()) reverse.Update(file);
        Assert.Equal(new long[] { 3, 4, 2, 5 }, forward.Top(100).Select(row => row.Id));
        Assert.Equal(forward.Top(100), reverse.Top(100));
    }

    [Fact]
    public void SkippedEntriesAndDirectoriesAreOmittedButUnknownAllocationIsRetained()
    {
        var index = new LargestFilesIndex();
        index.Update(File(2, "directory", 9999, flags: NodeFlags.Directory));
        int id = 3;
        foreach (var reason in Enum.GetValues<SkipReason>().Where(reason => reason != SkipReason.None))
            index.Update(File(id++, reason.ToString(), 9999) with { SkipReason = reason });
        var timestamp = new DateTimeOffset(2026, 11, 1, 12, 30, 0, TimeSpan.Zero);
        index.Update(File(20, "unknown.TxT", 123, flags: NodeFlags.SizeUnknown) with
        { Path = @"\\?\C:\root\unknown.TxT", AllocatedSize = null, LastModifiedUtc = timestamp });
        var row = Assert.Single(index.Top(100));
        Assert.Equal(@"C:\root\unknown.TxT", row.Path);
        Assert.Equal(123, row.LogicalBytes);
        Assert.Null(row.AllocatedBytes);
        Assert.Equal("Unknown", row.AllocatedText);
        Assert.Equal(".TXT", row.TypeText);
        Assert.Equal(timestamp, row.LastModifiedUtc);
        Assert.Equal("No extension", (row with { Path = @"C:\root\README" }).TypeText);
        Assert.Equal("Unknown", (row with { LastModifiedUtc = null }).LastModifiedText);
    }

    [Fact]
    public void AliasObservedBeforeOwnerDoesNotClaimZeroAllocation()
    {
        var index = new LargestFilesIndex();
        var identity = new FileIdentity(1, 2, 3);
        index.Update(File(3, "alias", 100, identity, NodeFlags.DuplicateHardLink));
        Assert.Null(Assert.Single(index.Top(100)).AllocatedBytes);
        index.Update(File(2, "owner", 100, identity));
        Assert.Equal(2, Assert.Single(index.Top(100)).Id);
        Assert.Equal(4096, Assert.Single(index.Top(100)).AllocatedBytes);
    }

    [Fact]
    public void UpsertsReplaceRankAndMetadataWithoutLeavingOldRowsOrStaleFrames()
    {
        var tree = Tree();
        var original = File(2, "original.bin", 10);
        Add(tree, original);
        Add(tree, File(3, "other.bin", 20));
        var before = tree.Frame();
        var replacement = original with { LogicalSize = 30, LastModifiedUtc = DateTimeOffset.UtcNow };
        Add(tree, replacement);
        var after = tree.Frame();
        Assert.Equal(new long[] { 3, 2 }, before.LargestFiles.Select(row => row.Id));
        Assert.Equal(new long[] { 2, 3 }, after.LargestFiles.Select(row => row.Id));
        Assert.Equal(replacement.LastModifiedUtc, after.LargestFiles[0].LastModifiedUtc);
        Add(tree, replacement with { SkipReason = SkipReason.Unreadable });
        Assert.Equal(3, Assert.Single(tree.Frame().LargestFiles).Id);
    }

    [Theory]
    [InlineData(ScanState.Completed)]
    [InlineData(ScanState.Cancelled)]
    [InlineData(ScanState.Failed)]
    public void LatestScanKeepsItsRankingUntilResetAndRetainsUserLimit(ScanState state)
    {
        var tree = Tree();
        tree.SetLargestFilesLimit(7);
        Add(tree, File(2, "first", 100));
        Assert.Single(tree.Frame().LargestFiles); // Available while scanning.
        tree.Apply(new(3, ScanUpdateKind.Completed, ScanSnapshot.Empty with { State = state }));
        Assert.Single(tree.Frame().LargestFiles);
        tree.Reset(@"D:\next");
        var next = tree.Frame();
        Assert.Empty(next.LargestFiles);
        Assert.Equal(7, next.LargestFilesLimit);
        Assert.Null(next.RevealFileId);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 1)]
    [InlineData(10001, 10000)]
    public void RequestedCountIsBounded(int requested, int expected)
    {
        var tree = Tree();
        tree.SetLargestFilesLimit(requested);
        Assert.Equal(expected, tree.Frame().LargestFilesLimit);
    }

    [Fact]
    public void RevealClearsSearchOpensCollapsedParentAndSelectsCorrectPageWithExpandedSiblings()
    {
        var tree = Tree();
        Add(tree, File(2, "parent", 0) with { Flags = NodeFlags.Directory, AllocatedSize = 0 });
        Add(tree, File(3, "parent\\sibling", 0) with { ParentId = 2, Flags = NodeFlags.Directory, AllocatedSize = 0 });
        for (int id = 4; id <= 603; id++)
            Add(tree, File(id, $"parent\\sibling\\file{id}", 1000) with { ParentId = 3 });
        tree.Toggle(3);
        Add(tree, File(604, "parent\\target", 1) with { ParentId = 2 });
        tree.Search("absent");
        Assert.True(tree.RevealFile(604));
        var frame = tree.Frame();
        Assert.Equal(@"C:\root\parent", frame.CurrentPath);
        Assert.Equal("", frame.Search);
        Assert.Equal(1, frame.Page);
        Assert.Equal(604, frame.RevealFileId);
        Assert.Contains(frame.Rows, row => row.Id == 604);
        Assert.Null(tree.Frame().RevealFileId); // A later scan frame must not steal selection.
        Assert.False(tree.RevealFile(999));
        Assert.False(tree.RevealFile(2));
        tree.Reset(@"D:\next");
        Assert.False(tree.RevealFile(604));
    }
}
