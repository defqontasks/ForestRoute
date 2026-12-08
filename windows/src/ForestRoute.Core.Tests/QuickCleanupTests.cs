using System.ComponentModel;
using System.Runtime.Versioning;
using System.Runtime.InteropServices;
using ForestRoute.Core.Cleanups;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class QuickCleanupTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Cutoff = Now.AddDays(-7);
    private static readonly CleanupTarget Target = new(CleanupKind.UserTemp, "Fixture Temp", @"C:\fixture", "Review app data.");

    private static ScanNode File(string path = @"C:\fixture\old.tmp") => new(1, null, path, Path.GetFileName(path),
        NodeFlags.None, 0, null, new(1, 2, 3), 123, 123, 4096, null, SkipReason.None, null)
    { CreatedUtc = Cutoff.AddDays(-1), LastModifiedUtc = Cutoff.AddDays(-1), Attributes = FileAttributes.Normal };

    private static CleanupPreview Preview(params ScanNode[] files) => new(Target, Cutoff, files,
        files.Sum(file => file.LogicalSize), files.Length, 0, [], true);

    [Fact]
    public void OnlyStrictlyOldCreationAndWriteDatesQualify()
    {
        Assert.True(CleanupPolicy.IsEligible(Target, File(), Cutoff));
        Assert.True(CleanupPolicy.IsEligible(Target, File() with { CreatedUtc = Cutoff.AddTicks(-1), LastModifiedUtc = Cutoff.AddTicks(-1) }, Cutoff));
        foreach (DateTimeOffset? date in new DateTimeOffset?[] { null, Cutoff, Cutoff.AddTicks(1), Now.AddYears(1) })
        {
            Assert.False(CleanupPolicy.IsEligible(Target, File() with { CreatedUtc = date }, Cutoff));
            Assert.False(CleanupPolicy.IsEligible(Target, File() with { LastModifiedUtc = date }, Cutoff));
        }
    }

    [Theory]
    [InlineData(@"C:\fixture-old\old.tmp")]
    [InlineData(@"C:\fixture\..\outside.tmp")]
    [InlineData(@"C:\other\old.tmp")]
    [InlineData(@"C:\fixture")]
    public void ScopeUsesCanonicalDirectoryBoundaries(string path) =>
        Assert.False(CleanupPolicy.IsEligible(Target, File(path), Cutoff));

    [Fact]
    public void NestedPathsAreCaseInsensitiveButRecycleBinIsNeverEligible()
    {
        Assert.True(CleanupPolicy.IsEligible(Target, File(@"c:\FIXTURE\child\old.tmp"), Cutoff));
        Assert.False(CleanupPolicy.IsEligible(Target with { Kind = CleanupKind.RecycleBin }, File(), Cutoff));
        Assert.False(CleanupPolicy.IsEligible(Target with { Root = null }, File(), Cutoff));
        Assert.False((Preview(File()) with { Target = Target with { Kind = CleanupKind.RecycleBin } }).CanClean);
    }

    [Fact]
    public void AllUnsafeFlagsAttributesErrorsAndMissingIdentityAreExcluded()
    {
        foreach (var flag in Enum.GetValues<NodeFlags>().Where(flag => flag is not NodeFlags.None and not NodeFlags.SizeUnknown))
            Assert.False(CleanupPolicy.IsEligible(Target, File() with { Flags = flag }, Cutoff));
        foreach (var attribute in new[] { FileAttributes.Directory, FileAttributes.ReparsePoint, FileAttributes.Hidden,
            FileAttributes.System, FileAttributes.ReadOnly, FileAttributes.Offline, (FileAttributes)0x40000, (FileAttributes)0x400000 })
            Assert.False(CleanupPolicy.IsEligible(Target, File() with { Attributes = attribute }, Cutoff));
        foreach (var reason in Enum.GetValues<SkipReason>().Where(reason => reason != SkipReason.None))
            Assert.False(CleanupPolicy.IsEligible(Target, File() with { SkipReason = reason }, Cutoff));
        Assert.False(CleanupPolicy.IsEligible(Target, File() with { Identity = null }, Cutoff));
        Assert.False(CleanupPolicy.IsEligible(Target, File() with { Error = new("file", "inspect", 5, "Denied") }, Cutoff));
        Assert.False(CleanupPolicy.IsEligible(Target, File() with { ReparseTag = 123 }, Cutoff));
        Assert.True(CleanupPolicy.IsEligible(Target, File() with { Flags = NodeFlags.SizeUnknown, AllocatedSize = null }, Cutoff));
    }

    private static SyntheticFileSystem Fixture()
    {
        var fs = new SyntheticFileSystem();
        FileEntry Old(string name, long size = 123) => SyntheticFileSystem.File(name, size) with
        { CreatedUtc = Cutoff.AddDays(-1), LastModifiedUtc = Cutoff.AddDays(-1) };
        fs.Directories[Target.Root!] = [Old("old.tmp"), Old("recent.tmp") with { CreatedUtc = Now },
            Old("hidden.tmp") with { Attributes = FileAttributes.Hidden }, SyntheticFileSystem.Directory("child"),
            SyntheticFileSystem.Directory("junction") with { Attributes = FileAttributes.Directory | FileAttributes.ReparsePoint },
            Old("denied.tmp"), Old("hardlink.tmp"), Old("missing-id.tmp")];
        fs.Directories[@"C:\fixture\child"] = [Old("nested.tmp", 7)];
        foreach (string name in new[] { "old.tmp", "child\\nested.tmp", "denied.tmp", "hardlink.tmp" })
            fs.Metadata[@"C:\fixture\" + name] = new(4096, new(1, 2, 3), name == "hardlink.tmp" ? 2u : 1u);
        return fs;
    }

    [Fact]
    public void FixturePreviewContainsOnlyEligibleNamesWithExactLogicalTotal()
    {
        List<string> checkedPaths = [];
        var result = new CleanupPlanner(Fixture(), (file, _) =>
        {
            checkedPaths.Add(file.Path);
            if (file.Name == "denied.tmp") throw new UnauthorizedAccessException("Not writable");
        }).Scan(Target, Now, default);
        Assert.True(result.Available);
        Assert.Equal(new[] { @"C:\fixture\child\nested.tmp", @"C:\fixture\old.tmp" }, result.Files.Select(file => file.Path));
        Assert.Equal(130, result.Bytes);
        Assert.Equal(6, result.Skipped);
        Assert.Equal(3, checkedPaths.Count);
        Assert.Contains("Not writable", Assert.Single(result.Issues));
    }

    [Fact]
    public void UnwritableRootAndBudgetExceededWithholdSelectionAndUnknownSizeIsNotZero()
    {
        var denied = new SyntheticFileSystem { EnumerateOverride = (_, _) => throw new Win32Exception(5) };
        var result = new CleanupPlanner(denied, (_, _) => { }).Scan(Target, Now, default);
        Assert.False(result.Available); Assert.False(result.CanClean); Assert.Null(result.Bytes);
        Assert.Equal("Unavailable", result.SizeText); Assert.NotEmpty(result.Issues);
        var limited = new CleanupPlanner(Fixture(), (_, _) => { }).Scan(Target, Now, default, entryLimit: 1);
        Assert.False(limited.Available); Assert.Empty(limited.Files); Assert.Null(limited.Bytes);
        Assert.Contains("limit", Assert.Single(limited.Issues));
    }

    [Fact]
    public void CancellationWithholdsPartialPreviews()
    {
        using var cancellation = new CancellationTokenSource();
        var planner = new CleanupPlanner(Fixture(), (_, _) => cancellation.Cancel());
        Assert.Throws<OperationCanceledException>(() => planner.Scan(Target, Now, cancellation.Token));
    }

    [Fact]
    public void UnreadableSubtreeIsReportedWhileAccessibleSiblingsRemain()
    {
        var fs = new SyntheticFileSystem
        {
            EnumerateOverride = (path, _) => path == Target.Root
                ? [SyntheticFileSystem.Directory("denied"), SyntheticFileSystem.File("eligible.tmp", 13) with
                    { CreatedUtc = Cutoff.AddDays(-1), LastModifiedUtc = Cutoff.AddDays(-1) }]
                : throw new UnauthorizedAccessException("No access to subtree"),
            MetadataOverride = (_, _) => new(4096, new(1, 2, 3)),
        };
        var result = new CleanupPlanner(fs, (_, _) => { }).Scan(Target, Now, default);
        Assert.True(result.Available); Assert.True(result.CanClean);
        Assert.Equal("eligible.tmp", Assert.Single(result.Files).Name);
        Assert.Equal(13, result.Bytes); Assert.Equal(1, result.Skipped);
        Assert.Contains("No access", Assert.Single(result.Issues));
    }

    [Fact]
    public void DirectoryDepthLimitWithholdsWholeTile()
    {
        var fs = new SyntheticFileSystem { EnumerateOverride = (_, _) => [SyntheticFileSystem.Directory("child")] };
        var result = new CleanupPlanner(fs, (_, _) => { }).Scan(Target, Now, default);
        Assert.False(result.Available); Assert.Empty(result.Files); Assert.Contains("limit", Assert.Single(result.Issues));
    }

    [Fact]
    public void WindowsTempWithoutDeletePermissionOffersNoCandidates()
    {
        var result = new CleanupPlanner(Fixture(), (_, _) => throw new UnauthorizedAccessException("Not writable"))
            .Scan(Target with { Kind = CleanupKind.WindowsTemp }, Now, default);
        Assert.Empty(result.Files); Assert.False(result.CanClean); Assert.Equal(0, result.Bytes);
        Assert.NotEmpty(result.Issues);
    }

    [Fact]
    public async Task NoSelectionOrNoConfirmationNeverCallsRecycler()
    {
        int calls = 0;
        Task Recycle(ScanNode _, DateTimeOffset cutoff) { calls++; return Task.CompletedTask; }
        await CleanupExecutor.ExecuteAsync([], true, Recycle, default);
        var result = await CleanupExecutor.ExecuteAsync([Preview(File())], false, Recycle, default);
        await CleanupExecutor.ExecuteAsync([Preview(File()) with { Available = false },
            Preview(File()) with { Target = Target with { Kind = CleanupKind.RecycleBin } }], true, Recycle, default);
        Assert.Equal(0, calls); Assert.Equal(0, result.Recycled); Assert.Equal(1, result.Remaining);
    }

    [Fact]
    public async Task ExecutorUsesOnlyConfirmedPreviewDeduplicatesAndReportsFailures()
    {
        List<string> called = [];
        var first = File(); var fail = File(@"C:\fixture\busy.tmp");
        var result = await CleanupExecutor.ExecuteAsync([Preview(first, fail, File(@"C:\outside.tmp")), Preview(first)], true,
            (file, cutoff) =>
            {
                Assert.Equal(Cutoff, cutoff); called.Add(file.Path);
                return file == fail ? Task.FromException(new IOException("Changed")) : Task.CompletedTask;
            }, default);
        Assert.Equal(new[] { first.Path, fail.Path }, called);
        Assert.Equal(1, result.Recycled); Assert.Equal(0, result.Remaining);
        Assert.Equal(fail.Path, Assert.Single(result.Failures).Path);
    }

    [Fact]
    public async Task CancellationStopsBetweenFilesAndRetainsCompletedCount()
    {
        using var cancellation = new CancellationTokenSource();
        var result = await CleanupExecutor.ExecuteAsync([Preview(File(), File(@"C:\fixture\second.tmp"))], true,
            (_, _) => { cancellation.Cancel(); return Task.CompletedTask; }, cancellation.Token);
        Assert.True(result.Cancelled); Assert.Equal(1, result.Recycled); Assert.Equal(1, result.Remaining);
    }
}

[SupportedOSPlatform("windows")]
public sealed class NativeQuickCleanupTests
{
    [WindowsFact]
    public void RecycleBinQueryMatchesWindows64BitAbi()
    {
        Assert.True(Environment.Is64BitProcess);
        Assert.Equal(24, Marshal.SizeOf<WindowsCleanupService.RecycleBinInfo>());
        Assert.Equal(new IntPtr(8), Marshal.OffsetOf<WindowsCleanupService.RecycleBinInfo>(nameof(WindowsCleanupService.RecycleBinInfo.Bytes)));
        Assert.Equal(new IntPtr(16), Marshal.OffsetOf<WindowsCleanupService.RecycleBinInfo>(nameof(WindowsCleanupService.RecycleBinInfo.Items)));
    }

    private static string OldFile(ScanFixture fixture, string name, int size = 123)
    {
        string path = fixture.File(name, size);
        System.IO.File.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-14));
        System.IO.File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-14));
        return path;
    }
    private static CleanupTarget Target(string root) => new(CleanupKind.UserTemp, "Isolated fixture", root, "Test data only.");

    [WindowsFact]
    public async Task NativePreviewSkipsRecentProtectedAndBusyFilesWithoutModifyingAnything()
    {
        using var fixture = new ScanFixture();
        string eligible = OldFile(fixture, "child\\eligible.tmp");
        string recent = fixture.File("recent.tmp", 33);
        string hidden = OldFile(fixture, "hidden.tmp");
        string readOnly = OldFile(fixture, "readonly.tmp");
        string busy = OldFile(fixture, "busy.tmp");
        System.IO.File.SetAttributes(hidden, FileAttributes.Hidden);
        System.IO.File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        try
        {
            using var writer = new FileStream(busy, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            var result = await new WindowsCleanupService().InspectAsync(Target(fixture.Root), default);
            Assert.Equal(eligible, Assert.Single(result.Files).Path);
            Assert.Equal(123, result.Bytes); Assert.Equal(4, result.Skipped);
            Assert.All(new[] { eligible, recent, hidden, readOnly, busy }, path => Assert.True(System.IO.File.Exists(path)));
        }
        finally { System.IO.File.SetAttributes(hidden, FileAttributes.Normal); System.IO.File.SetAttributes(readOnly, FileAttributes.Normal); }
    }

    [JunctionFact]
    public async Task JunctionsIncludingAncestorsAreNeverFollowed()
    {
        using var fixture = new ScanFixture(); using var outside = new ScanFixture();
        OldFile(outside, "elsewhere.tmp");
        fixture.Junction("junction", outside.Root);
        var service = new WindowsCleanupService();
        var result = await service.InspectAsync(Target(fixture.Root), default);
        Assert.Empty(result.Files); Assert.Equal(1, result.Skipped);
        var redirected = await service.InspectAsync(Target(Path.Combine(fixture.Root, "junction")), default);
        Assert.False(redirected.Available); Assert.Empty(redirected.Files);
    }

    [HardLinkFact]
    public async Task HardLinksAreNotOffered()
    {
        using var fixture = new ScanFixture();
        string source = OldFile(fixture, "source.tmp"); fixture.HardLink("alias.tmp", source);
        var result = await new WindowsCleanupService().InspectAsync(Target(fixture.Root), default);
        Assert.Empty(result.Files); Assert.Equal(2, result.Skipped);
    }

    [WindowsFact]
    public async Task ChangedFileIsRejectedBeforeShellAndNewFilesAreNotAddedToPreview()
    {
        using var fixture = new ScanFixture();
        string path = OldFile(fixture, "old.tmp");
        var result = await new WindowsCleanupService().InspectAsync(Target(fixture.Root), default);
        System.IO.File.AppendAllText(path, "changed");
        string added = OldFile(fixture, "new-arrival.tmp");
        var outcome = await CleanupExecutor.ExecuteAsync([result], true,
            (file, cutoff) => WindowsCleanupService.RecycleAsync(file, cutoff, IntPtr.Zero), default);
        Assert.Equal(0, outcome.Recycled); Assert.Single(outcome.Failures);
        Assert.True(System.IO.File.Exists(path)); Assert.True(System.IO.File.Exists(added));
    }

    [WindowsFact]
    public async Task NewlyProtectedFileIsRejectedEvenWhenSizeAndWriteDateStillMatch()
    {
        using var fixture = new ScanFixture();
        string path = OldFile(fixture, "old.tmp");
        var preview = await new WindowsCleanupService().InspectAsync(Target(fixture.Root), default);
        var node = Assert.Single(preview.Files);
        System.IO.File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            await Assert.ThrowsAsync<IOException>(() => WindowsCleanupService.RecycleAsync(node, preview.CutoffUtc, IntPtr.Zero));
            Assert.True(System.IO.File.Exists(path));
        }
        finally { System.IO.File.SetAttributes(path, FileAttributes.Normal); }
        System.IO.File.SetCreationTimeUtc(path, DateTime.UtcNow);
        await Assert.ThrowsAsync<IOException>(() => WindowsCleanupService.RecycleAsync(node, preview.CutoffUtc, IntPtr.Zero));
        Assert.True(System.IO.File.Exists(path));
    }

    [HardLinkFact]
    public async Task HardLinkCreatedAfterPreviewVetoesRecycling()
    {
        using var fixture = new ScanFixture();
        string path = OldFile(fixture, "old.tmp");
        var preview = await new WindowsCleanupService().InspectAsync(Target(fixture.Root), default);
        var node = Assert.Single(preview.Files);
        fixture.HardLink("new-alias.tmp", path);
        await Assert.ThrowsAsync<IOException>(() => WindowsCleanupService.RecycleAsync(node, preview.CutoffUtc, IntPtr.Zero));
        Assert.True(System.IO.File.Exists(path));
    }

    [WindowsFact]
    public async Task ConfirmedCleanupRecyclesOnlyFixtureFileAndRetainsFolderAndRecentFile()
    {
        using var fixture = new ScanFixture();
        string old = OldFile(fixture, "child\\throwaway.tmp");
        string recent = fixture.File("keep.tmp", 77);
        var preview = await new WindowsCleanupService().InspectAsync(Target(fixture.Root), default);
        Assert.Equal(old, Assert.Single(preview.Files).Path);
        var result = await CleanupExecutor.ExecuteAsync([preview], true,
            (file, cutoff) => WindowsCleanupService.RecycleAsync(file, cutoff, IntPtr.Zero), default)
            .WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(1, result.Recycled); Assert.Empty(result.Failures);
        Assert.False(System.IO.File.Exists(old)); Assert.True(System.IO.File.Exists(recent));
        Assert.True(Directory.Exists(Path.GetDirectoryName(old)));
        // Never empty the bin: the single throwaway test file remains recoverable there.
    }

    [WindowsFact]
    public void DefaultCatalogContainsOnlyExplicitTempRootsAndReadOnlyBin()
    {
        var targets = new WindowsCleanupService().Targets;
        Assert.Equal(new[] { CleanupKind.UserTemp, CleanupKind.WindowsTemp, CleanupKind.RecycleBin }, targets.Select(target => target.Kind));
        Assert.EndsWith("\\Temp", targets[0].Root); Assert.EndsWith("\\Temp", targets[1].Root);
        Assert.True(targets[2].IsReadOnly); Assert.Null(targets[2].Root);
    }
}
