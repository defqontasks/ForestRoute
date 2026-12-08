using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;
using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace ForestRoute.Core.Tests;

public sealed class VisualMapTests(ITestOutputHelper output)
{
    private static VisualMapEntry Entry(long id, long bytes, bool folder = false) =>
        new(id, $"item{id}", $@"C:\root\item{id}", folder, bytes);

    [Fact]
    public void AggregationConservesBytesAndUnknownCountsWithDeterministicLargestChildren()
    {
        var children = Enumerable.Range(2, 100).Select(id => Entry(id, id) with { UnknownSizes = id % 2 }).ToArray();
        var parent = Entry(1, children.Sum(child => child.Bytes), true);
        var first = VisualMapBuilder.Aggregate(parent, children, 8);
        var second = VisualMapBuilder.Aggregate(parent, children.Reverse(), 8);
        Assert.Equal(8, first.Count);
        Assert.Equal(first.Select(node => (node.Entry, node.AggregatedItems)), second.Select(node => (node.Entry, node.AggregatedItems)));
        Assert.Equal(parent.Bytes, first.Sum(node => node.Entry.Bytes));
        Assert.Equal(children.Sum(child => child.UnknownSizes), first.Sum(node => node.Entry.UnknownSizes));
        Assert.Equal(Enumerable.Range(95, 7).Reverse().Select(id => (long)id), first.Where(node => !node.IsAggregate).Select(node => node.Entry.Id));
        var other = Assert.Single(first, node => node.IsAggregate);
        Assert.Equal(93, other.AggregatedItems);
        Assert.Equal(parent.Id, other.Entry.Id);
        Assert.Equal(parent.Path, other.Entry.Path);
    }

    [Fact]
    public void ThresholdAndTiesAreStableAndZeroSizesNeverInventArea()
    {
        var parent = Entry(1, 302, true);
        var children = new[] { Entry(4, 100), Entry(2, 100), Entry(3, 100), Entry(5, 2), Entry(6, 0), Entry(7, -1) };
        var nodes = VisualMapBuilder.Aggregate(parent, children, 3, 10);
        Assert.Equal(new long[] { 1, 2, 3 }, nodes.Select(node => node.Entry.Id));
        Assert.Equal(102, nodes[0].Entry.Bytes);
        Assert.Equal(2, nodes[0].AggregatedItems);
        Assert.Equal(302, nodes.Sum(node => node.Entry.Bytes));
        Assert.Empty(VisualMapBuilder.Aggregate(parent, [Entry(8, 0)]));
    }

    [Fact]
    public void ExactlyAtLimitNeedsNoAggregateAndAllSmallChildrenBecomeOneGroup()
    {
        var children = Enumerable.Range(2, 32).Select(id => Entry(id, 1)).ToArray();
        Assert.All(VisualMapBuilder.Aggregate(Entry(1, 32, true), children), node => Assert.False(node.IsAggregate));
        var group = Assert.Single(VisualMapBuilder.Aggregate(Entry(1, 32, true), children, minimumBytes: 2));
        Assert.Equal(32, group.AggregatedItems);
        Assert.Equal(32, group.Entry.Bytes);
    }

    [Fact]
    public void HundredThousandSiblingsUseBoundedProjectionAndKeepEveryByte()
    {
        int reads = 0;
        IEnumerable<VisualMapEntry> Children(long id)
        {
            Assert.Equal(1, id);
            yield return Entry(2, 1_000_000);
            for (int i = 3; i < 100_003; i++) { reads++; yield return Entry(i, 1); }
        }
        var map = VisualMapBuilder.Build(Entry(1, 1_100_000, true), Children);
        Assert.Equal(100_000, reads);
        Assert.Equal(2, map.Children.Count);
        Assert.Equal(1_100_000, map.Children.Sum(node => node.Entry.Bytes));
        Assert.Equal(100_000, Assert.Single(map.Children, node => node.IsAggregate).AggregatedItems);
        Assert.True(Flatten(map).Count() <= VisualMapBuilder.MaximumNodes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void DeepWideTreesHaveHardNodeAndDepthLimitsAndConserveEachExpandedParent(int depth)
    {
        // An implicit arbitrarily deep tree: the builder must stop without requesting its leaves.
        int enumerations = 0;
        IEnumerable<VisualMapEntry> Children(long id)
        {
            enumerations++;
            int level = id < 10 ? 0 : id < 100 ? 1 : id < 1000 ? 2 : 3;
            for (int i = 0; i < 10; i++) yield return Entry(id * 10 + i, (long)Math.Pow(10, 5 - level), true);
        }
        var map = VisualMapBuilder.Build(Entry(1, 1_000_000, true), Children, depth);
        Assert.InRange(Flatten(map).Count(), 1, VisualMapBuilder.MaximumNodes);
        Assert.True(Depth(map) <= depth);
        Assert.InRange(enumerations, 1, VisualMapBuilder.MaximumNodes);
        Assert.All(Flatten(map).Where(node => node.Children.Count > 0), node =>
            Assert.Equal(node.Entry.Bytes, node.Children.Sum(child => child.Entry.Bytes)));
    }

    [Fact]
    public void HundredThousandScanNodesProjectWithoutChangingDiskUsageOrMaterializingTheWholeTree()
    {
        var tree = Tree();
        for (int i = 2; i < 100_003; i++) Add(tree, File(i, 1, $"file{i}.bin", i, i * 2));
        tree.Search("file100002");
        var watch = Stopwatch.StartNew();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var map = tree.VisualMap(false, 3)!;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        watch.Stop();
        var frame = tree.Frame();
        Assert.Equal("file100002", frame.Search);
        Assert.Single(frame.Rows);
        Assert.Equal(5_000_250_002L, map.Entry.Bytes);
        Assert.Equal(map.Entry.Bytes, map.Children.Sum(node => node.Entry.Bytes));
        Assert.InRange(Flatten(map).Count(), 1, VisualMapBuilder.MaximumNodes);
        Assert.Same(map, tree.VisualMap(false, 3));
        output.WriteLine($"100,002 scan nodes: projection {watch.Elapsed.TotalMilliseconds:F2} ms; allocated {allocated:N0} bytes; {Flatten(map).Count()} map nodes.");
    }

    [Theory]
    [InlineData(1200, 700)]
    [InlineData(700, 1200)]
    [InlineData(1, 1)]
    [InlineData(0.01, 10000)]
    public void SquarifiedRectanglesAreProportionalBoundedAndDoNotOverlap(double width, double height)
    {
        long[] weights = [500, 1, 200, 99, 100, 0, -4];
        var bounds = new MapRect(13, 17, width, height);
        var rectangles = TreemapLayout.Partition(weights, bounds);
        double total = weights.Where(weight => weight > 0).Sum();
        Assert.Equal(width * height, rectangles.Sum(rectangle => rectangle.Area), 6);
        for (int i = 0; i < rectangles.Count; i++)
        {
            var r = rectangles[i];
            if (weights[i] <= 0) { Assert.Equal(0, r.Area); continue; }
            Assert.InRange(r.X, bounds.X - 1e-7, bounds.X + width + 1e-7);
            Assert.InRange(r.Y, bounds.Y - 1e-7, bounds.Y + height + 1e-7);
            Assert.True(r.X + r.Width <= bounds.X + width + 1e-7);
            Assert.True(r.Y + r.Height <= bounds.Y + height + 1e-7);
            Assert.Equal(weights[i] / total * width * height, r.Area, 6);
            for (int j = i + 1; j < rectangles.Count; j++) AssertNoOverlap(r, rectangles[j]);
        }
        Assert.Equal(rectangles, TreemapLayout.Partition(weights, bounds));
    }

    [Fact]
    public void EmptyInvalidAndVeryLargeSizesRemainFinite()
    {
        var node = new VisualMapNode(Entry(1, 100), []);
        foreach (double invalid in new[] { 0, -1, double.NaN, double.PositiveInfinity })
        {
            Assert.Empty(TreemapLayout.Create(node, invalid, 200));
            Assert.Empty(TreemapLayout.Create(node, 200, invalid));
        }
        Assert.Empty(TreemapLayout.Create(node with { Entry = Entry(1, 0) }, 200, 200));
        var rectangles = TreemapLayout.Partition([long.MaxValue, long.MaxValue, 1], new(0, 0, 1000, 500));
        Assert.All(rectangles, rectangle => Assert.True(double.IsFinite(rectangle.Area)));
        Assert.Equal(500_000, rectangles.Sum(rectangle => rectangle.Area), 6);
        Assert.Empty(TreemapLayout.Partition([], new(0, 0, 100, 100)));
    }

    [Fact]
    public void NestedHeaderHitRegionsDoNotOverlapAndSmallViewCollapsesToFolder()
    {
        var leaf = new VisualMapNode(Entry(3, 100), []);
        var folder = new VisualMapNode(Entry(2, 100, true), [leaf]);
        var root = new VisualMapNode(Entry(1, 100, true), [folder]);
        var cells = TreemapLayout.Create(root, 500, 400);
        Assert.Equal(2, cells.Count);
        Assert.True(cells[0].HasVisibleChildren);
        AssertNoOverlap(cells[0].HitBounds, cells[1].HitBounds);
        Assert.Equal(3, cells[1].Node.Entry.Id);
        var small = Assert.Single(TreemapLayout.Create(root, 50, 40));
        Assert.Equal(2, small.Node.Entry.Id);
        Assert.False(small.HasVisibleChildren);
        Assert.Equal(small.Bounds, small.HitBounds);
    }

    [Fact]
    public void ScanProjectionUsesWholeRootDeduplicatedBytesAndSeparateDiskTotals()
    {
        var tree = Tree();
        Add(tree, File(2, 1, "branch", 0, 0) with { Flags = NodeFlags.Directory });
        Add(tree, File(3, 2, "branch\\owner.bin", 1000, 4096));
        Add(tree, File(4, 1, "alias.bin", 1000, 0) with { Flags = NodeFlags.DuplicateHardLink, CountedLogicalSize = 0 });
        Add(tree, File(5, 1, "cloud.bin", 500, 0) with { Flags = NodeFlags.OnlineOnly });
        Add(tree, File(6, 1, "unknown.bin", 100, null) with { Flags = NodeFlags.SizeUnknown });
        tree.Navigate(2); tree.Search("no match"); tree.SortSize(false); tree.Page(1);
        var logical = tree.VisualMap(false, 3)!;
        var allocated = tree.VisualMap(true, 3)!;
        Assert.Equal(1600, logical.Entry.Bytes);
        Assert.Equal(4096, allocated.Entry.Bytes);
        Assert.Equal(1, allocated.Entry.UnknownSizes);
        Assert.DoesNotContain(Flatten(logical), node => node.Entry.Id == 4);
        Assert.Contains(Flatten(logical), node => node.Entry.Id == 3);
        Assert.Equal(1, allocated.Entry.Id);
        Assert.Same(allocated, tree.VisualMap(true, 3));
        Add(tree, File(7, 2, "branch\\new.bin", 200, 4096));
        Assert.Equal(1800, tree.VisualMap(false, 3)!.Entry.Bytes);
        Assert.Equal(1600, logical.Entry.Bytes); // Published snapshots remain immutable.
        Assert.Equal(4096, allocated.Entry.Bytes);
        tree.Reset(@"D:\next");
        Assert.Null(tree.VisualMap(false, 3));
    }

    [Theory]
    [InlineData(ScanState.Completed)]
    [InlineData(ScanState.Cancelled)]
    [InlineData(ScanState.Failed)]
    public void LatestOrPartialScanRemainsAvailableAndFolderRootAndPagedFileCanBeRevealed(ScanState state)
    {
        var tree = Tree();
        Add(tree, File(2, 1, "branch", 0, 0) with { Flags = NodeFlags.Directory });
        for (int i = 3; i < 1003; i++) Add(tree, File(i, 2, $"branch\\file{i}.bin", i, 4096));
        tree.Apply(new(2000, ScanUpdateKind.Completed, ScanSnapshot.Empty with { State = state }));
        Assert.NotNull(tree.VisualMap(false, 3));
        tree.Search("no match");
        Assert.True(tree.RevealNode(3));
        var file = tree.Frame();
        Assert.Equal(2, file.Page);
        Assert.Contains(file.Rows, row => row.Id == 3);
        Assert.Equal(3, file.RevealFileId);
        Assert.Equal("", file.Search);
        Assert.True(tree.RevealNode(2));
        Assert.Equal(2, tree.Frame().RevealFileId);
        Assert.True(tree.RevealNode(1));
        var root = tree.Frame();
        Assert.Equal(1, root.RevealFileId);
        Assert.Equal(1, root.Rows[0].Id);
        Assert.Null(tree.Frame().RevealFileId);
        Assert.False(tree.RevealNode(9999));
    }

    [WindowsFact]
    public async Task ControllerMapAndRevealRejectStaleGenerationAndWorkWithNativeScan()
    {
        using var fixture = new ScanFixture();
        fixture.File(@"branch\leaf.bin", 12345);
        await using var controller = new ExplorerController(_ => Task.CompletedTask);
        Assert.Null(await controller.GetVisualMapAsync(0, false));
        await controller.StartAsync(fixture.Root).WaitAsync(TimeSpan.FromSeconds(10));
        long generation = controller.Generation;
        var map = await controller.GetVisualMapAsync(generation, false);
        Assert.NotNull(map);
        Assert.Equal(12345, map.Root.Entry.Bytes);
        Assert.True(await controller.RevealNodeAsync(generation, map.Root.Entry.Id).WaitAsync(TimeSpan.FromSeconds(3)));
        await controller.StartAsync(fixture.DirectoryPath("empty")).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(await controller.GetVisualMapAsync(generation, false));
        Assert.False(await controller.RevealNodeAsync(generation, map.Root.Entry.Id));
        var empty = await controller.GetVisualMapAsync(controller.Generation, false);
        Assert.NotNull(empty);
        Assert.Equal(0, empty.Root.Entry.Bytes);
        await controller.DisposeAsync();
        Assert.Null(await controller.GetVisualMapAsync(controller.Generation, false));
        Assert.False(await controller.RevealNodeAsync(controller.Generation, 1));
    }

    private static IEnumerable<VisualMapNode> Flatten(VisualMapNode node) =>
        new[] { node }.Concat(node.Children.SelectMany(Flatten));
    private static int Depth(VisualMapNode node) => node.Children.Count == 0 ? 0 : 1 + node.Children.Max(Depth);
    private static void AssertNoOverlap(MapRect a, MapRect b) => Assert.True(
        Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X) <= 1e-7 ||
        Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y) <= 1e-7);
    private static ScanNode File(long id, long? parent, string name, long logical, long? allocated) =>
        new(id, parent, @"C:\root\" + name, name.Split('\\')[^1], NodeFlags.None, 0, null, null,
            logical, logical, allocated, null, SkipReason.None, null);
    private static void Add(ExplorerTree tree, ScanNode node) => tree.Apply(new(node.Id, ScanUpdateKind.Node, ScanSnapshot.Empty, node));
    private static ExplorerTree Tree()
    {
        var tree = new ExplorerTree();
        tree.Reset(@"C:\root");
        Add(tree, File(1, null, "root", 0, 0) with { Flags = NodeFlags.Directory });
        return tree;
    }
}
