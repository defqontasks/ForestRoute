using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class SunburstTests
{
    private static VisualMapNode Node(long id, long bytes, params VisualMapNode[] children) =>
        new(new(id, $"item{id}", $@"C:\fixture\item{id}", children.Length > 0, bytes), children);
    private static VisualMapNode Fixture() => Node(1, 1000,
        Node(2, 600, Node(4, 400), Node(5, 200)), Node(3, 400, Node(6, 400, Node(7, 400))));

    [Theory]
    [InlineData(1200, 700)]
    [InlineData(500, 900)]
    [InlineData(1, 1)]
    public void FixtureProducesProportionalNonOverlappingHierarchicalRings(double width, double height)
    {
        var root = Fixture();
        var segments = SunburstLayout.Create(root, width, height);
        Assert.Equal(6, segments.Count);
        Assert.Equal(3, segments.Select(segment => segment.Depth).Distinct().Count());
        Assert.Equal(Math.Tau, segments.Where(segment => segment.Depth == 0).Sum(segment => segment.SweepAngle), 12);
        foreach (var segment in segments)
        {
            Assert.True(segment.SweepAngle > 0);
            Assert.True(segment.OuterRadius > segment.InnerRadius);
            Assert.InRange(segment.OuterRadius, 0, Math.Min(width, height) / 2 + 1e-9);
            Assert.Equal(width / 2, segment.CenterX);
            Assert.Equal(height / 2, segment.CenterY);
            Assert.InRange(segment.StartAngle, 0, Math.Tau);
            Assert.InRange(segment.StartAngle + segment.SweepAngle, 0, Math.Tau + 1e-12);
            foreach (var peer in segments.Where(peer => peer.Depth == segment.Depth && peer != segment))
                Assert.True(segment.StartAngle + segment.SweepAngle <= peer.StartAngle + 1e-12 ||
                    peer.StartAngle + peer.SweepAngle <= segment.StartAngle + 1e-12);
            foreach (var child in segment.Node.Children)
            {
                var childSegment = Assert.Single(segments, item => item.Node == child);
                Assert.Equal(segment.Depth + 1, childSegment.Depth);
                Assert.Equal(segment.OuterRadius, childSegment.InnerRadius, 10);
                Assert.InRange(childSegment.StartAngle, segment.StartAngle, segment.StartAngle + segment.SweepAngle);
                Assert.True(childSegment.StartAngle + childSegment.SweepAngle <= segment.StartAngle + segment.SweepAngle + 1e-12);
                Assert.Equal(segment.SweepAngle * child.Entry.Bytes / segment.Node.Entry.Bytes, childSegment.SweepAngle, 12);
            }
        }
        Assert.Equal(Math.Tau * 0.6, segments[0].SweepAngle, 12);
        Assert.Equal(segments, SunburstLayout.Create(root, width, height));
    }

    [Fact]
    public void EmptyAndInvalidSizesHaveNoSegments()
    {
        Assert.Empty(SunburstLayout.Create(Node(1, 0), 600, 600));
        Assert.Empty(SunburstLayout.Create(Node(1, -10), 600, 600));
        foreach (double invalid in new[] { 0, -1, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.Empty(SunburstLayout.Create(Fixture(), invalid, 600));
            Assert.Empty(SunburstLayout.Create(Fixture(), 600, invalid));
        }
    }

    [Fact]
    public void SingleLeafAndSingleChildMakeFullRingsAndIgnoreZeroBytes()
    {
        var leaf = Node(1, 1);
        var only = Assert.Single(SunburstLayout.Create(leaf, 400, 400));
        Assert.Same(leaf, only.Node);
        Assert.Equal(Math.Tau, only.SweepAngle);
        var root = Node(1, 1, Node(2, 0), Node(3, -1), Node(4, 1));
        only = Assert.Single(SunburstLayout.Create(root, 400, 400));
        Assert.Equal(4, only.Node.Entry.Id);
        Assert.Equal(Math.Tau, only.SweepAngle);
    }

    [Fact]
    public void VeryLargeWeightsAndPartialParentTotalsRemainFinite()
    {
        // Sibling sums can exceed Int64 and can differ from a partial scan's parent total.
        var segments = SunburstLayout.Create(Node(1, 1, Node(2, long.MaxValue), Node(3, long.MaxValue)), 800, 600);
        Assert.Equal(2, segments.Count);
        Assert.All(segments, segment => Assert.Equal(Math.PI, segment.SweepAngle, 12));
        Assert.All(segments, segment => Assert.True(double.IsFinite(segment.OuterRadius)));
    }

    [Fact]
    public void BoundedProjectionKeepsAggregatedBytesInSunburst()
    {
        var root = VisualMapBuilder.Build(new(1, "root", @"C:\fixture", true, 100_000),
            _ => Enumerable.Range(2, 100_000).Select(id => new VisualMapEntry(id, "file.bin", @"C:\fixture\file.bin", false, 1)));
        var segments = SunburstLayout.Create(root, 700, 700);
        Assert.InRange(segments.Count, 1, VisualMapBuilder.MaximumNodes);
        Assert.Equal(100_000, segments.Sum(segment => segment.Node.Entry.Bytes));
        Assert.Equal(Math.Tau, segments.Sum(segment => segment.SweepAngle), 12);
        Assert.True(Assert.Single(segments).Node.IsAggregate);
    }

    [Fact]
    public void ZoomIncludesIntermediateFoldersAndBackAndBreadcrumbReturnToAncestors()
    {
        var root = Fixture();
        var snapshot = new VisualMapSnapshot(10, false, root);
        var navigation = new VisualMapNavigation();
        navigation.Apply(snapshot);
        Assert.False(navigation.CanGoBack);
        Assert.True(navigation.Zoom(snapshot, root.Children[1].Children[0]));
        Assert.Equal(new long[] { 1, 3, 6 }, navigation.Breadcrumbs.Select(entry => entry.Id));
        Assert.Equal(6, navigation.RootId);
        var zoom = new VisualMapSnapshot(10, false, root.Children[1].Children[0]);
        navigation.Apply(zoom);
        Assert.Equal(7, Assert.Single(SunburstLayout.Create(zoom.Root, 400, 400)).Node.Entry.Id);
        Assert.True(navigation.Back());
        Assert.Equal(3, navigation.RootId);
        Assert.True(navigation.GoTo(0));
        Assert.Equal(1, navigation.RootId);
        Assert.False(navigation.Back());
        Assert.False(navigation.GoTo(999));
    }

    [Fact]
    public void NavigationRejectsStaleForeignAndAggregateNodesAndResetsForNewScan()
    {
        var root = Fixture();
        var snapshot = new VisualMapSnapshot(10, false, root);
        var navigation = new VisualMapNavigation();
        navigation.Apply(snapshot);
        Assert.False(navigation.Zoom(snapshot, root));
        Assert.False(navigation.Zoom(snapshot, Node(2, 600)));
        Assert.False(navigation.Zoom(snapshot, root.Children[0] with { AggregatedItems = 3 }));
        Assert.False(navigation.Zoom(snapshot with { Generation = 9 }, root.Children[0]));
        Assert.True(navigation.Zoom(snapshot, root.Children[0]));
        navigation.Apply(snapshot with { Generation = 11 });
        Assert.False(navigation.CanGoBack);
        Assert.Equal(1, navigation.RootId);
        navigation.Reset();
        Assert.Null(navigation.RootId);
        Assert.Empty(navigation.Breadcrumbs);
        Assert.False(navigation.Back());
    }

    [Fact]
    public void ZoomReprojectsBelowOriginalDepthWithoutChangingExplorerOrTotals()
    {
        var tree = new ExplorerTree();
        tree.Reset(@"C:\fixture");
        for (int id = 1; id <= 6; id++)
        {
            bool directory = id < 6;
            var node = new ScanNode(id, id == 1 ? null : id - 1, $@"C:\fixture\item{id}", $"item{id}",
                directory ? NodeFlags.Directory : NodeFlags.None, 0, null, null,
                directory ? 0 : 123, directory ? 0 : 123, directory ? 0 : 4096, null, SkipReason.None, null);
            tree.Apply(new(id, ScanUpdateKind.Node, ScanSnapshot.Empty, node));
        }
        tree.Search("unchanged");
        var original = tree.VisualMap(false, 1)!;
        Assert.Empty(original.Children[0].Children);
        var zoom = tree.VisualMap(false, 3, 3)!;
        Assert.Equal(3, zoom.Entry.Id);
        Assert.Equal(123, zoom.Entry.Bytes);
        Assert.Contains(SunburstLayout.Create(zoom, 600, 600), segment => segment.Node.Entry.Id == 6);
        Assert.Same(zoom, tree.VisualMap(false, 3, 3));
        var disk = tree.VisualMap(true, 3, 3)!;
        Assert.Equal(4096, disk.Entry.Bytes);
        Assert.Equal("unchanged", tree.Frame().Search);
        Assert.Null(tree.VisualMap(false, 3, 999));
        Assert.Equal(1, tree.VisualMap(false, 3)!.Entry.Id);
        Assert.Equal(123, original.Entry.Bytes);
    }

    [WindowsFact]
    public async Task NativeScanSupportsZoomAndRejectsPreviousGenerationRootIds()
    {
        using var fixture = new ScanFixture();
        fixture.File(@"branch\nested\photo.png", 12345);
        await using var controller = new ExplorerController(_ => Task.CompletedTask);
        await controller.StartAsync(fixture.Root).WaitAsync(TimeSpan.FromSeconds(10));
        long generation = controller.Generation;
        var initial = (await controller.GetVisualMapAsync(generation, false, 1))!;
        var folder = Assert.Single(initial.Root.Children);
        var zoom = (await controller.GetVisualMapAsync(generation, false, 3, folder.Entry.Id))!;
        Assert.Equal(folder.Entry.Id, zoom.Root.Entry.Id);
        Assert.Equal(2, SunburstLayout.Create(zoom.Root, 400, 400).Count);
        Assert.Equal(12345, zoom.Root.Entry.Bytes);
        await controller.StartAsync(fixture.DirectoryPath("empty")).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(await controller.GetVisualMapAsync(generation, false, 3, folder.Entry.Id));
        var empty = (await controller.GetVisualMapAsync(controller.Generation, false))!;
        Assert.Empty(SunburstLayout.Create(empty.Root, 400, 400));
    }

    [Theory]
    [InlineData("photo.PNG", VisualMapCategory.Images)]
    [InlineData("report.pdf", VisualMapCategory.Documents)]
    [InlineData("music.flac", VisualMapCategory.Audio)]
    [InlineData("clip.mp4", VisualMapCategory.Video)]
    [InlineData("backup.zip", VisualMapCategory.Archives)]
    [InlineData("tool.exe", VisualMapCategory.Applications)]
    [InlineData("app.cs", VisualMapCategory.Code)]
    [InlineData("README", VisualMapCategory.Other)]
    public void CategoryUsesFileTypeInsteadOfScanId(string name, VisualMapCategory expected)
    {
        var node = Node(1, 10);
        node = node with { Entry = node.Entry with { Name = name } };
        Assert.Equal(expected, VisualMapCategories.For(node));
        Assert.Equal(expected, VisualMapCategories.For(node with { Entry = node.Entry with { Id = 999 } }));
        Assert.Equal(VisualMapCategory.Folders, VisualMapCategories.For(node with { Entry = node.Entry with { IsDirectory = true } }));
        Assert.Equal(VisualMapCategory.Grouped, VisualMapCategories.For(node with { AggregatedItems = 5 }));
    }
}
