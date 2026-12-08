using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class OldFilesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static ScanNode File(long id, DateTimeOffset? write, DateTimeOffset? access = null) =>
        new(id, 1, $@"C:\root\file{id:D4}.bin", $"file{id:D4}.bin", NodeFlags.None,
            0, null, new(1, (ulong)id, 0), 123, 123, 4096, null, SkipReason.None, null)
        { LastModifiedUtc = write, LastAccessUtc = access };

    private static OldFilesResult Query(IEnumerable<ScanNode> nodes, OldFilesFilter? filter = null,
        int page = 0, IReadOnlySet<long>? excluded = null) => OldFilesResult.Create(7, ExplorerState.Completed,
        nodes, filter ?? OldFilesFilter.OlderThanYears(OldFileDateField.LastWrite, Now, 1), page, excluded, default);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void YearBucketsExcludeExactBoundaryNewerAndFutureDates(int years)
    {
        var filter = OldFilesFilter.OlderThanYears(OldFileDateField.LastWrite, Now, years);
        var cutoff = Now.AddYears(-years);
        Assert.Equal(cutoff, filter.CutoffUtc);
        Assert.True(filter.Matches(File(2, cutoff.AddTicks(-1))));
        Assert.False(filter.Matches(File(3, cutoff)));
        Assert.False(filter.Matches(File(4, cutoff.AddTicks(1))));
        Assert.False(filter.Matches(File(5, Now.AddDays(1))));
    }

    [Fact]
    public void CalendarYearsHandleLeapDayInsteadOfAssuming365Days()
    {
        var leapDay = new DateTimeOffset(2024, 2, 29, 8, 30, 0, TimeSpan.Zero);
        var filter = OldFilesFilter.OlderThanYears(OldFileDateField.LastWrite, leapDay, 1);
        Assert.Equal(new DateTimeOffset(2023, 2, 28, 8, 30, 0, TimeSpan.Zero), filter.CutoffUtc);
        Assert.False(filter.Matches(File(2, new(2023, 2, 28, 12, 0, 0, TimeSpan.Zero))));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonPositiveYearBucketsAreRejected(int years) => Assert.Throws<ArgumentOutOfRangeException>(() =>
        OldFilesFilter.OlderThanYears(OldFileDateField.LastWrite, Now, years));

    [Fact]
    public void CustomCutoffComparesInstantsAcrossTimeZoneOffsets()
    {
        var cutoff = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.FromHours(1));
        var filter = new OldFilesFilter(OldFileDateField.LastWrite, cutoff);
        Assert.True(filter.Matches(File(2, cutoff.ToOffset(TimeSpan.FromHours(-7)).AddTicks(-1))));
        Assert.False(filter.Matches(File(3, cutoff.ToUniversalTime())));
        Assert.False(filter.Matches(File(4, cutoff.AddTicks(1))));
    }

    [Fact]
    public void AccessAndWriteAreIndependentAndUnavailableDatesHaveNoFallback()
    {
        var write = OldFilesFilter.OlderThanYears(OldFileDateField.LastWrite, Now, 1);
        var access = write with { Field = OldFileDateField.LastAccess };
        ScanNode[] files = [File(2, Now.AddYears(-3), Now), File(3, Now, Now.AddYears(-3)),
            File(4, Now.AddYears(-3)), File(5, null, Now.AddYears(-3)), File(6, null)];
        Assert.Equal(new long[] { 2, 4 }, Query(files, write).Files.Select(row => row.Id));
        Assert.Equal(new long[] { 3, 5 }, Query(files, access).Files.Select(row => row.Id));
        Assert.Equal(2, Query(files, write).MissingDates);
        Assert.Equal(2, Query(files, access).MissingDates);
        Assert.False(access.Matches(files[2]));
        Assert.False(write.Matches(files[4]));
    }

    [Fact]
    public void DirectoriesAndSkippedEntriesAreOmittedWithoutInflatingMissingDates()
    {
        var old = File(2, Now.AddYears(-3));
        List<ScanNode> nodes = [old with { Id = 3, Flags = NodeFlags.Directory, LastModifiedUtc = null }];
        foreach (var skip in Enum.GetValues<SkipReason>().Where(value => value != SkipReason.None))
            nodes.Add(old with { Id = 10 + (int)skip, SkipReason = skip });
        nodes.Add(old with { Id = 20, Flags = NodeFlags.ReparsePoint, ReparseTag = ScanPolicy.SymlinkTag });
        nodes.Add(old with { Flags = NodeFlags.SizeUnknown, AllocatedSize = null });
        var result = Query(nodes);
        Assert.Equal(2, Assert.Single(result.Files).Id);
        Assert.Equal(0, result.MissingDates);
        Assert.Null(result.Files[0].Node.AllocatedSize);
        Assert.Equal("123 B", result.Files[0].SizeText);
    }

    [Fact]
    public void HardLinkNamesRemainSeparateAndRecycledNamesStayExcluded()
    {
        var owner = File(2, Now.AddYears(-3)) with { Flags = NodeFlags.HardLink };
        var alias = owner with { Id = 3, Path = @"C:\root\alias.bin", Flags = NodeFlags.HardLink | NodeFlags.DuplicateHardLink,
            CountedLogicalSize = 0, AllocatedSize = 0, HardLinkToNodeId = 2 };
        Assert.Equal(2, Query([owner, alias]).TotalFiles);
        var result = Query([owner, alias], excluded: new HashSet<long> { owner.Id });
        Assert.Equal(alias, Assert.Single(result.Files).Node);
        Assert.Equal("123 B", result.Files[0].SizeText); // Logical length, not reclaimed bytes.
    }

    [Fact]
    public void PagingIsCompleteStableAndClampedIncludingEmptyResults()
    {
        var nodes = Enumerable.Range(2, 405).Select(id => File(id, Now.AddYears(-3))).Reverse().ToArray();
        var first = Query(nodes);
        var second = Query(nodes, page: 1);
        var last = Query(nodes, page: int.MaxValue);
        Assert.Equal(405, first.TotalFiles);
        Assert.Equal(200, first.Files.Count);
        Assert.False(first.HasPrevious);
        Assert.True(first.HasNext);
        Assert.True(second.HasPrevious);
        Assert.True(second.HasNext);
        Assert.Equal(2, last.Page);
        Assert.Equal(5, last.Files.Count);
        Assert.False(last.HasNext);
        Assert.Equal(Enumerable.Range(2, 405).Select(id => (long)id),
            first.Files.Concat(second.Files).Concat(last.Files).Select(row => row.Id));
        Assert.Equal(first.Files, Query(nodes.Reverse(), page: -50).Files);
        Assert.Equal(0, Query([], page: 500).Page);
        Assert.Equal("0 files", Query([]).PageText);
    }

    [Fact]
    public void OldestDatePrecedesPathAndQueryHonorsCancellation()
    {
        var result = Query([File(2, Now.AddYears(-2)), File(3, Now.AddYears(-4))]);
        Assert.Equal(new long[] { 3, 2 }, result.Files.Select(row => row.Id));
        Assert.Throws<OperationCanceledException>(() => OldFilesResult.Create(1, ExplorerState.Scanning,
            [File(2, Now.AddYears(-2))], result.Filter, 0, null, new CancellationToken(true)));
    }

    [Theory]
    [InlineData(ExplorerState.Scanning)]
    [InlineData(ExplorerState.Cancelled)]
    [InlineData(ExplorerState.Failed)]
    public void PartialScanStateIsPreserved(ExplorerState state)
    {
        var result = OldFilesResult.Create(42, state, [File(2, Now.AddYears(-2))],
            OldFilesFilter.OlderThanYears(OldFileDateField.LastWrite, Now, 1), 0, null, default);
        Assert.Equal(state, result.State);
        Assert.Equal(42, result.Generation);
        Assert.Single(result.Files);
    }
}
