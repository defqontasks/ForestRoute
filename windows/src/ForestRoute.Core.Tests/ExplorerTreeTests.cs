using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class ExplorerTreeTests
{
    [Fact]
    public void WindowsScanRowsKeepWarningsThroughNavigationSearchAndReset()
    {
        var classifier = new DeleteRiskClassifier(@"C:\Windows", @"C:\ProgramData", @"D:\ForestRoute", []);
        var tree = new ExplorerTree(classifier);
        tree.Reset(@"\\?\C:\Windows");
        Add(tree, Node(1, null, @"\\?\C:\Windows"));
        Add(tree, Node(2, 1, @"\\?\C:\Windows\System32"));
        Add(tree, Node(3, 2, @"\\?\C:\Windows\System32\kernel32.dll", false, 1200, 4096));
        Assert.All(tree.Frame().Rows, row => Assert.Equal(DeleteRiskLevel.Windows, row.DeleteRisk.Level));
        tree.Toggle(2);
        Assert.Equal(3, tree.Frame().Rows.Count);
        tree.Navigate(2);
        Assert.Equal(@"C:\Windows\System32", tree.Frame().CurrentPath);
        Assert.Equal(2, tree.Frame().Rows.Count);
        tree.Search("kernel32");
        tree.SetSizeDisplay(true);
        var file = Assert.Single(tree.Frame().Rows);
        Assert.Equal(DeleteRiskLevel.Windows, file.DeleteRisk.Level);
        Assert.Equal(4096, file.AllocatedBytes);
        tree.Navigate(1);
        Assert.Equal(@"C:\Windows", tree.Frame().CurrentPath);

        tree.Reset(@"C:\Users\Owner\Documents");
        Add(tree, Node(1, null, @"C:\Users\Owner\Documents"));
        Add(tree, Node(2, 1, @"C:\Users\Owner\Documents\report.docx", false, 12, 4096));
        Assert.All(tree.Frame().Rows, row => Assert.Equal(DeleteRiskLevel.None, row.DeleteRisk.Level));
    }

    [Fact]
    public void SizeSortAndAllocationModeKeepHierarchyAndUseTheActualParent()
    {
        var tree = Sample();
        Add(tree, Node(6, 1, @"C:\root\allocated.bin", false, 1, 65536));
        Assert.Equal(new long[] { 1, 2, 5, 6 }, tree.Frame().Rows.Select(row => row.Id));
        tree.SetSizeDisplay(true);
        var allocated = tree.Frame();
        Assert.Equal(new long[] { 1, 6, 2, 5 }, allocated.Rows.Select(row => row.Id));
        Assert.Equal(100.0 * 65536 / 73728, allocated.Rows[1].PercentOfParent, 6);
        Assert.All(allocated.Rows, row => Assert.True(row.ShowAllocated));
        tree.Toggle(2);
        Assert.Equal(new long[] { 1, 6, 2, 3, 5 }, tree.Frame().Rows.Select(row => row.Id));
        tree.Search("Lake");
        Assert.Equal(100, Assert.Single(tree.Frame().Rows).PercentOfParent);
        tree.Search("");
        tree.SortSize(false);
        Assert.Equal(new long[] { 1, 2, 3, 5, 6 }, tree.Frame().Rows.Select(row => row.Id));
    }

    [Fact]
    public void SortRunsBeforePagingAndModeChangesResetThePage()
    {
        var tree = new ExplorerTree();
        tree.Reset(@"C:\root");
        Add(tree, Node(1, null, @"C:\root"));
        for (int id = 2; id < 1100; id++) Add(tree, Node(id, 1, $@"C:\root\file{id}", false, id, 1100 - id));
        Assert.Equal(1099, tree.Frame().Rows[1].Id);
        tree.Page(1);
        Assert.Equal(600, tree.Frame().Rows[0].Id);
        tree.SetSizeDisplay(true);
        Assert.Equal(0, tree.Frame().Page);
        Assert.Equal(2, tree.Frame().Rows[1].Id);
        tree.Search("file");
        tree.SortSize(false);
        Assert.Equal(1099, tree.Frame().Rows[0].Id);
    }

    [Fact]
    public void PermissionWarningCountsUniqueUnreadableDirectoriesOnlyAndResetClearsIt()
    {
        var tree = Sample();
        var directory = Node(6, 1, @"C:\root\private");
        Add(tree, directory);
        var error = new ScanError(directory.Path, "Enumerate directory", 5, "Access denied");
        var update = new ScanUpdate(10, ScanUpdateKind.Error, ScanSnapshot.Empty,
            directory with { Error = error, SkipReason = SkipReason.Unreadable }, error);
        tree.Apply(update); tree.Apply(update);
        var file = Node(7, 1, @"C:\root\denied.bin", false);
        Add(tree, file);
        tree.Apply(update with { Node = file with { Error = error, SkipReason = SkipReason.Unreadable } });
        var missing = Node(8, 1, @"C:\root\missing");
        Add(tree, missing);
        tree.Apply(update with { Node = missing with { Error = error with { NativeErrorCode = 3 }, SkipReason = SkipReason.Unreadable } });
        Assert.Equal(1, tree.Frame().PermissionSkippedFolders);
        Assert.Equal(directory.Path, Assert.Single(tree.Frame().PermissionSkippedPaths));
        tree.Reset(@"D:\next");
        Assert.Equal(0, tree.Frame().PermissionSkippedFolders);
        Assert.Empty(tree.Frame().PermissionSkippedPaths);
    }

    [Fact]
    public void TimestampAndUnknownAllocationSurviveErrorReplacement()
    {
        var tree = Sample();
        var timestamp = new DateTimeOffset(2026, 10, 18, 12, 30, 0, TimeSpan.Zero);
        var node = Node(6, 1, @"C:\root\unknown", false, 1024, null, NodeFlags.SizeUnknown) with { LastModifiedUtc = timestamp };
        Add(tree, node);
        var error = new ScanError(node.Path, "Read metadata", 5, "Access denied");
        tree.Apply(new(7, ScanUpdateKind.Error, ScanSnapshot.Empty, node with { Error = error }, error));
        tree.SetSizeDisplay(true); tree.Search("unknown");
        var row = Assert.Single(tree.Frame().Rows);
        Assert.Equal(timestamp, row.LastModifiedUtc);
        Assert.EndsWith(" + ?", row.SizeDisplayText);
        Assert.Equal(0, row.PercentOfParent);
    }

    private static ScanNode Node(long id, long? parent, string path, bool folder = true,
        long logical = 0, long? allocated = 0, NodeFlags flags = NodeFlags.None) =>
        new(id, parent, path, path.TrimEnd('\\').Split('\\')[^1], flags | (folder ? NodeFlags.Directory : 0),
            0, null, null, logical, logical, allocated, null, SkipReason.None, null);

    private static void Add(ExplorerTree tree, ScanNode node) =>
        tree.Apply(new(node.Id, ScanUpdateKind.Node, ScanSnapshot.Empty, node));

    private static ExplorerTree Sample()
    {
        var tree = new ExplorerTree();
        tree.Reset(@"C:\root");
        Add(tree, Node(1, null, @"C:\root"));
        Add(tree, Node(2, 1, @"C:\root\Photos"));
        Add(tree, Node(3, 2, @"C:\root\Photos\Summer"));
        Add(tree, Node(4, 3, @"C:\root\Photos\Summer\Lake.JPG", false, 1200, 4096));
        Add(tree, Node(5, 1, @"C:\root\notes.txt", false, 20, 4096));
        return tree;
    }

    [Fact]
    public void EmptyAndResetHaveNoStaleRowsTotalsSearchOrBreadcrumbs()
    {
        var empty = new ExplorerTree().Frame();
        Assert.Equal(ExplorerState.Empty, empty.State);
        Assert.Empty(empty.Rows);
        var tree = Sample();
        tree.Navigate(3);
        tree.Search("lake");
        tree.Cancelling();
        tree.Fail("old error");
        tree.Reset(@"D:\new");
        var frame = tree.Frame();
        Assert.Equal(ExplorerState.Scanning, frame.State);
        Assert.Equal(@"D:\new", frame.CurrentPath);
        Assert.Empty(frame.Rows);
        Assert.Empty(frame.Breadcrumbs);
        Assert.Equal("", frame.Search);
        Assert.Null(frame.Totals);
        Assert.Null(frame.Error);
        Assert.False(frame.CancellationRequested);
    }

    [Fact]
    public void BreadcrumbsNavigateBackWithoutInventingAncestorsOutsideScan()
    {
        var tree = Sample();
        tree.Navigate(3);
        var frame = tree.Frame();
        Assert.Equal(new long[] { 1, 2, 3 }, frame.Breadcrumbs.Select(c => c.Id));
        Assert.Equal(new[] { @"C:\root", "Photos", "Summer" }, frame.Breadcrumbs.Select(c => c.Name));
        Assert.Equal(@"C:\root\Photos\Summer", frame.CurrentPath);
        tree.Navigate(frame.Breadcrumbs[0].Id);
        Assert.Single(tree.Frame().Breadcrumbs);
        tree.Navigate(4); // A file must not become a folder view.
        tree.Navigate(999);
        Assert.Equal(@"C:\root", tree.Frame().CurrentPath);
    }

    [Theory]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"\\?\C:\", @"C:\")]
    [InlineData(@"\\?\UNC\server\share\", @"\\server\share\")]
    [InlineData(@"\\server\share\folder", @"\\server\share\folder")]
    public void RootBreadcrumbPreservesDriveAndUncRoots(string path, string display)
    {
        var tree = new ExplorerTree();
        tree.Reset(path);
        Add(tree, Node(1, null, path));
        var crumb = Assert.Single(tree.Frame().Breadcrumbs);
        Assert.Equal(display, crumb.Name);
        Assert.Equal(display, crumb.Path);
        Assert.Equal(display, crumb.ToString());
    }

    [Fact]
    public void ExpansionIsHierarchicalAndCountsRollUpThroughCollapsedNodes()
    {
        var tree = Sample();
        Assert.Equal(new long[] { 1, 2, 5 }, tree.Frame().Rows.Select(r => r.Id));
        var root = tree.Frame().Rows[0];
        Assert.Equal(1220, root.LogicalBytes);
        Assert.Equal(8192, root.AllocatedBytes);
        Assert.Equal(2, root.Files);
        Assert.Equal(2, root.Folders); // Excludes the current folder itself.
        tree.Toggle(2);
        tree.Toggle(3);
        Assert.Equal(new[] { 0, 1, 2, 3, 1 }, tree.Frame().Rows.Select(r => r.Depth));
        tree.Toggle(2);
        Assert.Equal(new long[] { 1, 2, 5 }, tree.Frame().Rows.Select(r => r.Id));
        tree.Toggle(5);
        tree.Toggle(999);
        Assert.Equal(3, tree.Frame().Rows.Count);
    }

    [Fact]
    public void SearchMatchesNamesAcrossWholeScanIncludingCollapsedAndOtherFolders()
    {
        var tree = Sample();
        tree.Navigate(3);
        tree.Search("  NOTES  ");
        var row = Assert.Single(tree.Frame().Rows);
        Assert.Equal(5, row.Id);
        Assert.Equal(0, row.Depth);
        tree.Search("lake");
        Assert.Equal(4, Assert.Single(tree.Frame().Rows).Id);
        tree.Search("root");
        Assert.Equal(1, Assert.Single(tree.Frame().Rows).Id); // Not a path search.
        tree.Search("missing");
        Assert.Empty(tree.Frame().Rows);
        tree.Navigate(2);
        Assert.Equal("", tree.Frame().Search);
        Assert.Equal(2, tree.Frame().Rows[0].Id);
    }

    [Fact]
    public void SearchReceivesNewMatchesDuringScanAndClearingRestoresTree()
    {
        var tree = Sample();
        tree.Search("jpg");
        Add(tree, Node(6, 2, @"C:\root\Photos\new.jpg", false, 200, 4096));
        Assert.Equal(new long[] { 4, 6 }, tree.Frame().Rows.Select(r => r.Id));
        tree.Search("  ");
        Assert.Equal(new long[] { 1, 2, 5 }, tree.Frame().Rows.Select(r => r.Id));
        Assert.Equal(1420, tree.Frame().Rows[0].LogicalBytes);
    }

    [Fact]
    public void PagedRowsAreBoundedAndPageClampsAfterCollapse()
    {
        var tree = new ExplorerTree();
        tree.Reset(@"C:\root");
        Add(tree, Node(1, null, @"C:\root"));
        for (int id = 2; id <= 1202; id++) Add(tree, Node(id, 1, $@"C:\root\file{id}", false));
        var first = tree.Frame();
        Assert.Equal(500, first.Rows.Count);
        Assert.Equal(1202, first.TotalRows);
        Assert.False(first.HasPrevious);
        Assert.True(first.HasNext);
        tree.Page(1);
        Assert.Equal(501, tree.Frame().Rows[0].Id);
        tree.Page(1);
        Assert.Equal(202, tree.Frame().Rows.Count);
        Assert.False(tree.Frame().HasNext);
        tree.Page(1);
        Assert.Equal(2, tree.Frame().Page);
        tree.Toggle(1);
        Assert.Single(tree.Frame().Rows);
        Assert.Equal(0, tree.Frame().Page);
        tree.Page(-1);
        Assert.Equal(0, tree.Frame().Page);
    }

    [Fact]
    public void AggregatesRespectCoreDedupUnknownSizesAndErrorReplacement()
    {
        var tree = Sample();
        Add(tree, Node(6, 2, @"C:\root\Photos\alias", false, 1200, 0,
            NodeFlags.DuplicateHardLink) with { CountedLogicalSize = 0 });
        var unknown = Node(7, 2, @"C:\root\Photos\unknown", false, 800, null, NodeFlags.SizeUnknown);
        Add(tree, unknown);
        var error = new ScanError(unknown.Path, "Read metadata", 5, "Access denied");
        tree.Apply(new(8, ScanUpdateKind.Error, ScanSnapshot.Empty with { Errors = 1 },
            unknown with { Flags = unknown.Flags | NodeFlags.Error, Error = error }, error));
        var root = tree.Frame().Rows[0];
        Assert.Equal(2020, root.LogicalBytes);
        Assert.Equal(8192, root.AllocatedBytes);
        Assert.Equal(4, root.Files);
        Assert.Equal(1, root.Errors);
        Assert.Equal(1, root.UnknownSizes);
        Assert.EndsWith(" + ?", root.AllocatedText);
        tree.Search("alias");
        Assert.Equal(0, Assert.Single(tree.Frame().Rows).LogicalBytes);
        tree.Search("unknown");
        Assert.Equal("Access denied", Assert.Single(tree.Frame().Rows).Detail);
    }

    [Theory]
    [InlineData(ScanState.Completed, ExplorerState.Completed, false)]
    [InlineData(ScanState.Cancelled, ExplorerState.Cancelled, true)]
    [InlineData(ScanState.Failed, ExplorerState.Failed, true)]
    public void TerminalStatesRetainRowsAndMarkPartial(ScanState scan, ExplorerState expected, bool partial)
    {
        var tree = Sample();
        tree.Apply(new(6, ScanUpdateKind.Completed, ScanSnapshot.Empty with { State = scan }));
        Assert.Equal(expected, tree.Frame().State);
        Assert.Equal(partial, tree.Frame().IsPartial);
        Assert.Equal(3, tree.Frame().Rows.Count);
        Assert.False(tree.Frame().IsScanning);
    }

    [Fact]
    public void UnreadableRootIsFailedAndCompletedChildErrorsRemainVisible()
    {
        var tree = Sample();
        tree.Apply(new(6, ScanUpdateKind.Completed, ScanSnapshot.Empty with { State = ScanState.Completed, Errors = 1 }));
        Assert.Contains("Completed with scan errors", tree.Frame().StateText);
        var root = Node(1, null, @"C:\root") with { SkipReason = SkipReason.Unreadable };
        tree.Apply(new(7, ScanUpdateKind.Error, ScanSnapshot.Empty, root));
        tree.Apply(new(8, ScanUpdateKind.Completed, ScanSnapshot.Empty with { State = ScanState.Completed }));
        Assert.Equal(ExplorerState.Failed, tree.Frame().State);
        Assert.True(tree.Frame().IsPartial);
    }

    [Theory]
    [InlineData(0, "B")]
    [InlineData(1024, "KiB")]
    [InlineData(1099511627776, "TiB")]
    [InlineData(long.MaxValue, "EiB")]
    public void SizeFormattingCoversLargeValues(long value, string unit) => Assert.EndsWith(" " + unit, SizeText.Format(value));
}
