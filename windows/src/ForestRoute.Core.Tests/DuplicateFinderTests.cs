using ForestRoute.Core.Duplicates;
using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class DuplicateFinderTests
{
    private sealed class Reader(Func<ScanNode, string>? hash = null) : IDuplicateContentReader
    {
        internal List<long> Reads { get; } = [];
        public string Hash(ScanNode node, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Reads.Add(node.Id);
            return hash?.Invoke(node) ?? "same content";
        }
    }

    private sealed class ProgressLog : IProgress<DuplicateProgress>
    {
        internal List<DuplicateProgress> Values { get; } = [];
        public void Report(DuplicateProgress value) => Values.Add(value);
    }

    private static ScanNode File(long id, long size = 10, FileIdentity? identity = null, NodeFlags flags = NodeFlags.None) =>
        new(id, 0, @"C:\fixture\" + id + ".bin", id + ".bin", flags, 0, null,
            identity ?? new FileIdentity(1, (ulong)id, 0), size, size, size, null, SkipReason.None, null);

    private static DuplicateScanSnapshot Snapshot(params ScanNode[] nodes) => new(7, @"C:\fixture", ExplorerState.Completed, nodes);

    [Fact]
    public async Task OnlySharedSizesAreHashedAndDifferentContentIsNotGrouped()
    {
        var reader = new Reader(n => n.Id == 3 ? "different content" : "same content");
        var progress = new ProgressLog();
        var result = await new DuplicateFinder(reader).FindAsync(Snapshot(File(1), File(2), File(3), File(4, 11)), progress: progress);
        Assert.Equal(new long[] { 1, 2, 3 }, reader.Reads);
        Assert.Equal(new long[] { 1, 2 }, Assert.Single(result.Copies).Files.Select(f => f.Node.Id));
        Assert.Empty(result.HardLinks);
        Assert.Equal(3, result.HashedFiles);
        Assert.Equal(new DuplicateProgress(0, 3), progress.Values[0]);
        Assert.Equal(new DuplicateProgress(3, 3), progress.Values[^1]);
    }

    [Fact]
    public async Task HardLinksAreSeparateAndOnlyOneNamePerIdentityIsHashed()
    {
        var source = File(1, identity: new(1, 10, 20));
        var alias = File(2, identity: source.Identity, flags: NodeFlags.HardLink | NodeFlags.DuplicateHardLink);
        var reader = new Reader();
        var result = await new DuplicateFinder(reader).FindAsync(Snapshot(alias, source, File(3)));
        Assert.Equal(new long[] { 1, 3 }, reader.Reads);
        var copies = Assert.Single(result.Copies);
        Assert.Equal(DuplicateGroupKind.Copies, copies.Kind);
        Assert.Equal(2, copies.Files.Count);
        Assert.Equal(2, copies.Files[0].KnownNames);
        var links = Assert.Single(result.HardLinks);
        Assert.Equal(DuplicateGroupKind.HardLinks, links.Kind);
        Assert.Equal(new long[] { 1, 2 }, links.Files.Select(f => f.Node.Id));
        Assert.All(links.Files, file =>
        {
            Assert.True(file.HasHardLinks);
            Assert.Equal(2, file.KnownNames);
        });
    }

    [Fact]
    public async Task HardLinksAloneNeverTriggerHashingOrBecomeDuplicates()
    {
        var source = File(1);
        var reader = new Reader();
        var result = await new DuplicateFinder(reader).FindAsync(Snapshot(source, File(2, identity: source.Identity)));
        Assert.Empty(reader.Reads);
        Assert.Empty(result.Copies);
        Assert.Equal(2, Assert.Single(result.HardLinks).Files.Count);
    }

    [Fact]
    public async Task FullIdentityIncludesVolumeAndHighBitsAndZeroLengthFilesStillCompare()
    {
        var reader = new Reader();
        var result = await new DuplicateFinder(reader).FindAsync(Snapshot(
            File(1, 0, new(1, 3, 4)), File(2, 0, new(2, 3, 4)), File(3, 0, new(1, 3, 5))));
        Assert.Equal(3, Assert.Single(result.Copies).Files.Count);
        Assert.Empty(result.HardLinks);
        Assert.Equal(3, result.HashedFiles);
    }

    [Fact]
    public async Task UnsafeAndUnknownEntriesNeverReachTheContentReader()
    {
        var flags = new[] { NodeFlags.Directory, NodeFlags.ReparsePoint, NodeFlags.Error, NodeFlags.Excluded,
            NodeFlags.OnlineOnly, NodeFlags.CloudPlaceholder, NodeFlags.IdentityUnknown, NodeFlags.SizeUnknown };
        var nodes = flags.Select((f, i) => File(i + 1, flags: f)).ToList();
        nodes.Add(File(20) with { Identity = null });
        nodes.Add(File(21) with { SkipReason = SkipReason.Unreadable });
        nodes.Add(File(22, -1));
        nodes.AddRange([File(30), File(31)]);
        var reader = new Reader();
        var result = await new DuplicateFinder(reader).FindAsync(Snapshot(nodes.ToArray()));
        Assert.Equal(new long[] { 30, 31 }, reader.Reads);
        Assert.Equal(10, result.SkippedFiles);
        Assert.Single(result.Copies);
    }

    [Fact]
    public async Task ReadFailuresAreBoundedAndDoNotDiscardReadableCopies()
    {
        var reader = new Reader(n => n.Id < 102 ? throw new IOException("changed or inaccessible") : "matching");
        var result = await new DuplicateFinder(reader).FindAsync(Snapshot(Enumerable.Range(1, 103).Select(i => File(i)).ToArray()));
        Assert.Equal(101, result.SkippedFiles);
        Assert.Equal(100, result.Issues.Count);
        Assert.Equal(2, result.HashedFiles);
        Assert.Equal(2, Assert.Single(result.Copies).Files.Count);
    }

    [Fact]
    public async Task CancellationStopsBetweenFilesAndIsNotReportedAsAnUnreadableFile()
    {
        using var cancellation = new CancellationTokenSource();
        var reader = new Reader(_ => { cancellation.Cancel(); return "hash"; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DuplicateFinder(reader)
            .FindAsync(Snapshot(File(1), File(2), File(3)), cancellation.Token));
        Assert.Single(reader.Reads);
    }

    [Fact]
    public async Task EmptyAndPartialSnapshotsRetainTheirScopeAndExternalHardLinkWarning()
    {
        var finder = new DuplicateFinder(new Reader());
        Assert.Empty((await finder.FindAsync(Snapshot())).Copies);
        var scan = Snapshot(File(1, flags: NodeFlags.HardLink)) with { State = ExplorerState.Cancelled };
        var result = await finder.FindAsync(scan);
        Assert.Same(scan, result.Scan);
        Assert.Empty(result.Copies);
        Assert.True(Assert.Single(Assert.Single(result.HardLinks).Files).HasHardLinks);
    }
}
