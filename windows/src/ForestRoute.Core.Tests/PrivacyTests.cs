using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using ForestRoute.Core.Privacy;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class PrivacyTests
{
    private static BrowserPrivacyRow Row(string browser = "edge", PrivacyDataKind kind = PrivacyDataKind.Cache,
        PrivacyAvailability availability = PrivacyAvailability.Available) => new(browser, browser, kind, availability,
            [new(1, null, @"C:\fixture\cache.bin", "cache.bin", NodeFlags.None, 0, null, new(1, 1, 0), 123, 123, 123, null, SkipReason.None, null)], 123, "Fixture");
    private static PrivacySelection Selected(params BrowserPrivacyRow[] rows)
    {
        var selection = new PrivacySelection(new(rows, [], new(100, 1)));
        foreach (var row in rows) selection.SetSelected(row.Id, true);
        return selection;
    }
    [Fact]
    public void DefaultAndRefreshedSelectionsAreEmptyAndUnsupportedRowsCannotBeSelected()
    {
        var snapshot = new PrivacySnapshot([Row(), Row("firefox", PrivacyDataKind.History), Row("chrome", availability: PrivacyAvailability.Partial)], [], new(0, 0));
        var selection = new PrivacySelection(snapshot);
        Assert.Empty(selection.Selected);
        foreach (var row in snapshot.Rows) selection.SetSelected(row.Id, true);
        Assert.Equal("edge", Assert.Single(selection.Selected).BrowserId);
        Assert.Empty(new PrivacySelection(snapshot).Selected);
        Assert.All(PrivacySnapshot.Empty.Rows, row => Assert.False(row.CanClean));
    }
    [Fact]
    public async Task EmptySelectionNeverConfirmsOrMutates()
    {
        var backend = new FakeBackend();
        var result = await new PrivacyActions(backend).CleanAsync(new(PrivacySnapshot.Empty), _ => throw new Exception("Should not ask"), 0, default);
        Assert.False(result.Attempted); Assert.Equal(0, backend.Writes);
    }
    [Fact]
    public async Task CancelledBrowserConfirmationNeverTouchesBackend()
    {
        var backend = new FakeBackend(); int prompts = 0;
        var result = await new PrivacyActions(backend).CleanAsync(Selected(Row()), request =>
        {
            prompts++; Assert.Equal(PrivacyConfirmationKind.BrowserCleanup, request.Kind);
            Assert.Equal(@"C:\fixture\cache.bin", Assert.Single(request.Files!));
            return Task.FromResult(false);
        }, 0, default);
        Assert.True(result.Cancelled); Assert.False(result.Attempted); Assert.Equal(1, prompts); Assert.Equal(0, backend.Writes);
    }
    [Fact]
    public async Task AcceptedBrowserCleanupUsesOnlyExplicitSelectionAndReportsFailures()
    {
        var backend = new FakeBackend { RecycleFailure = true };
        var result = await new PrivacyActions(backend).CleanAsync(Selected(Row()), _ => Task.FromResult(true), 0, default);
        Assert.True(result.Attempted); Assert.Equal(1, result.Failed); Assert.Equal(0, result.Recycled); Assert.Equal(0, result.Remaining);
        Assert.Single(result.Issues!); Assert.Equal(1, backend.Recycles); Assert.Equal(0, backend.Empties);
    }
    [Fact]
    public async Task StopDuringConfirmationLeavesFilesUntouched()
    {
        var backend = new FakeBackend(); using var cancellation = new CancellationTokenSource();
        var result = await new PrivacyActions(backend).CleanAsync(Selected(Row()), _ => { cancellation.Cancel(); return Task.FromResult(true); }, 0, cancellation.Token);
        Assert.True(result.Cancelled); Assert.False(result.Attempted); Assert.Equal(0, backend.Writes);
    }
    [Fact]
    public async Task StopAfterFirstFileReportsRemainingAndDoesNotContinue()
    {
        var backend = new FakeBackend(); using var cancellation = new CancellationTokenSource();
        backend.OnRecycle = cancellation.Cancel;
        var row = Row(); row = row with { Files = [row.Files[0], row.Files[0] with { Path = @"C:\fixture\second.bin" }], Bytes = 246 };
        var result = await new PrivacyActions(backend).CleanAsync(Selected(row), _ => Task.FromResult(true), 0, cancellation.Token);
        Assert.Equal(1, result.Recycled); Assert.Equal(1, result.Remaining); Assert.True(result.Cancelled); Assert.Equal(1, backend.Recycles);
    }
    [Theory]
    [InlineData(false, false, 1, 0)]
    [InlineData(true, false, 2, 0)]
    [InlineData(true, true, 2, 1)]
    public async Task EmptyBinRequiresTwoDistinctConfirmations(bool first, bool second, int prompts, int writes)
    {
        var backend = new FakeBackend(); var seen = new List<PrivacyConfirmationKind>();
        var result = await new PrivacyActions(backend).EmptyBinAsync(request =>
        {
            seen.Add(request.Kind);
            if (seen.Count == 2) { Assert.Contains("cannot be undone", request.Description); Assert.Contains("not a secure erase", request.Description); }
            return Task.FromResult(seen.Count == 1 ? first : second);
        }, 0, default);
        Assert.Equal(prompts, seen.Count); Assert.Equal(PrivacyConfirmationKind.EmptyRecycleBin, seen[0]);
        if (prompts == 2) Assert.Equal(PrivacyConfirmationKind.PermanentEmptyRecycleBin, seen[1]);
        Assert.Equal(writes, backend.Empties); Assert.Equal(writes == 1, result.Attempted); Assert.Equal(writes == 0, result.Cancelled);
    }
    [Fact]
    public async Task StopAfterSecondBinConfirmationStillPreventsEmptying()
    {
        var backend = new FakeBackend(); using var cancellation = new CancellationTokenSource(); int prompts = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PrivacyActions(backend).EmptyBinAsync(_ =>
        { if (++prompts == 2) cancellation.Cancel(); return Task.FromResult(true); }, 0, cancellation.Token));
        Assert.Equal(0, backend.Empties);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task RecentItemsUsesConfirmation(bool accept)
    {
        var backend = new FakeBackend();
        var result = await new PrivacyActions(backend).ClearRecentAsync(request =>
        { Assert.Equal(PrivacyConfirmationKind.RecentItems, request.Kind); return Task.FromResult(accept); }, default);
        Assert.Equal(accept ? 1 : 0, backend.Recent); Assert.Equal(accept, result.Attempted); Assert.Equal(0, backend.Empties);
    }
    [Fact]
    public async Task BinBackendErrorDoesNotClaimSuccess()
    {
        var backend = new FakeBackend { BinFailure = true };
        await Assert.ThrowsAsync<IOException>(() => new PrivacyActions(backend).EmptyBinAsync(_ => Task.FromResult(true), 0, default));
    }
    [SupportedOSPlatform("windows")]
    [WindowsFact]
    public async Task FixturePreviewsMeasureKnownCacheHistoryAndSidecarSizesWithoutReadingContent()
    {
        using var fixture = new ScanFixture();
        string edge = fixture.DirectoryPath("Edge"); string chrome = fixture.DirectoryPath("Chrome");
        string firefox = fixture.DirectoryPath("Firefox"); string firefoxCache = fixture.DirectoryPath("FirefoxCache");
        fixture.File(@"Edge\Default\Cache\Cache_Data\a", 1024);
        fixture.File(@"Edge\Default\Code Cache\js\b", 2048);
        fixture.File(@"Edge\Default\History", 4096); fixture.File(@"Edge\Default\History-wal", 512);
        fixture.File(@"Edge\Default\Cookies", 9000); fixture.File(@"Edge\Default\Login Data", 9000);
        fixture.File(@"Chrome\Profile 1\Cache\data", 500); fixture.File(@"Chrome\Profile 2\Cache\data", 700);
        fixture.File(@"Chrome\Profile 1\History", 800);
        fixture.File(@"FirefoxCache\abc.default\cache2\entries\a", 600);
        fixture.File(@"Firefox\abc.default\places.sqlite", 1600);
        fixture.File(@"Firefox\abc.default\places.sqlite-wal", 400);
        var snapshot = new WindowsPrivacyPreview().Capture([
            new("edge", "Microsoft Edge", edge, null, true), new("chrome", "Google Chrome", chrome, null, true),
            new("firefox", "Firefox", firefox, firefoxCache, true)], new(0, 0), default);
        var rows = snapshot.Rows.ToDictionary(row => row.Id);
        Assert.Empty(snapshot.Issues); Assert.Equal(6, rows.Count);
        Assert.Equal(3072, rows["edge:Cache"].Bytes); Assert.Equal(2, rows["edge:Cache"].Files.Count);
        Assert.Equal(4608, rows["edge:History"].Bytes); Assert.Equal(2, rows["edge:History"].Files.Count);
        Assert.Equal(1200, rows["chrome:Cache"].Bytes); Assert.Equal(2, rows["chrome:Cache"].Files.Count);
        Assert.Equal(800, rows["chrome:History"].Bytes); Assert.Equal(600, rows["firefox:Cache"].Bytes);
        Assert.Equal(2000, rows["firefox:History"].Bytes); Assert.False(rows["firefox:History"].CanClean);
        Assert.Contains("bookmarks", rows["firefox:History"].Note);
        Assert.DoesNotContain(snapshot.Rows.SelectMany(row => row.Files), file => file.Name is "Cookies" or "Login Data");
        // The real files remain intact when confirmation is cancelled; the backend is always a fake.
        var fake = new FakeBackend();
        await new PrivacyActions(fake).CleanAsync(Selected(rows["edge:Cache"]), _ => Task.FromResult(false), 0, default);
        Assert.All(snapshot.Rows.SelectMany(row => row.Files), file => Assert.Equal(file.LogicalSize, new FileInfo(file.Path).Length));
        Assert.Equal(0, fake.Writes);
    }
    [SupportedOSPlatform("windows")]
    [WindowsFact]
    public void MissingBrowserAndInstalledWithoutProfileAreDistinct()
    {
        using var fixture = new ScanFixture();
        var snapshot = new WindowsPrivacyPreview().Capture([
            new("edge", "Edge", Path.Combine(fixture.Root, "missing"), null, false),
            new("chrome", "Chrome", Path.Combine(fixture.Root, "missing2"), null, true)], new(null, null), default);
        Assert.All(snapshot.Rows.Take(2), row => { Assert.Equal(PrivacyAvailability.Missing, row.Availability); Assert.Null(row.Bytes); Assert.Contains("not detected", row.Note); });
        Assert.All(snapshot.Rows.Skip(2), row => { Assert.Equal(0, row.Bytes); Assert.Contains("installed", row.Note); Assert.False(row.CanClean); });
    }
    [SupportedOSPlatform("windows")]
    [JunctionFact]
    public void ProfileJunctionsAreNotFollowedAndAffectedRowsCannotBeCleaned()
    {
        using var fixture = new ScanFixture(); using var outside = new ScanFixture();
        outside.File(@"Cache\a", 4096); fixture.DirectoryPath("Edge");
        fixture.Junction(@"Edge\Default", outside.Root);
        var snapshot = new WindowsPrivacyPreview().Capture([new("edge", "Edge", Path.Combine(fixture.Root, "Edge"), null, true)], new(0, 0), default);
        Assert.NotEmpty(snapshot.Issues); Assert.All(snapshot.Rows, row => { Assert.Empty(row.Files); Assert.False(row.CanClean); Assert.Equal(PrivacyAvailability.Partial, row.Availability); });
    }
    [SupportedOSPlatform("windows")]
    [WindowsFact]
    public void PreviewCanBeStoppedAndBoundedWithoutAnyMutation()
    {
        using var fixture = new ScanFixture(); fixture.File(@"Edge\Default\Cache\a", 100);
        var locations = new[] { new PrivacyBrowserLocation("edge", "Edge", Path.Combine(fixture.Root, "Edge"), null, true) };
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => new WindowsPrivacyPreview().Capture(locations, new(0, 0), cancellation.Token));
        var snapshot = new WindowsPrivacyPreview().Capture(locations, new(0, 0), default, entryLimit: 1);
        Assert.NotEmpty(snapshot.Issues); Assert.All(snapshot.Rows, row => Assert.False(row.CanClean));
        Assert.True(File.Exists(Path.Combine(fixture.Root, @"Edge\Default\Cache\a")));
    }
    [SupportedOSPlatform("windows")]
    [WindowsFact]
    public void DeniedLocationIsReportedAsUnknownAndNeverSelectable()
    {
        using var fixture = new ScanFixture();
        string edge = fixture.DirectoryPath("Edge"); fixture.File(@"Edge\Default\Cache\a", 4096);
        var directory = new DirectoryInfo(edge);
        byte[] original = directory.GetAccessControl().GetSecurityDescriptorBinaryForm();
        var restricted = directory.GetAccessControl(); using var current = WindowsIdentity.GetCurrent();
        restricted.AddAccessRule(new FileSystemAccessRule(current.User!, FileSystemRights.ListDirectory, AccessControlType.Deny));
        try
        {
            directory.SetAccessControl(restricted);
            var snapshot = new WindowsPrivacyPreview().Capture([new("edge", "Edge", edge, null, true)], new(0, 0), default);
            Assert.NotEmpty(snapshot.Issues); Assert.Contains(snapshot.Issues, issue => issue.Path == edge);
            Assert.All(snapshot.Rows, row => { Assert.Equal(PrivacyAvailability.Partial, row.Availability); Assert.Null(row.Bytes); Assert.False(row.CanClean); });
        }
        finally
        {
            var restored = new DirectorySecurity(); restored.SetSecurityDescriptorBinaryForm(original, AccessControlSections.Access);
            directory.SetAccessControl(restored);
        }
    }
    [SupportedOSPlatform("windows")]
    [WindowsFact]
    public void CloudOnlyFilesAreSkippedWithoutCountingLogicalBytes()
    {
        using var fixture = new ScanFixture(); string edge = fixture.DirectoryPath("Edge");
        string path = fixture.File(@"Edge\Default\Cache\offline", 4096);
        try
        {
            File.SetAttributes(path, FileAttributes.Offline);
            var snapshot = new WindowsPrivacyPreview().Capture([new("edge", "Edge", edge, null, true)], new(0, 0), default);
            var row = snapshot.Rows.Single(row => row.Kind == PrivacyDataKind.Cache);
            Assert.Empty(row.Files); Assert.Null(row.Bytes); Assert.False(row.CanClean);
            Assert.Contains(snapshot.Issues, issue => issue.Message.Contains("cloud"));
        }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
    }
    [SupportedOSPlatform("windows")]
    [WindowsFact]
    public void NetworkProfilesAreRejectedBeforeEnumeration()
    {
        var snapshot = new WindowsPrivacyPreview().Capture([new("edge", "Edge", @"\\unreachable.invalid\profiles", null, false)], new(0, 0), default);
        Assert.All(snapshot.Rows, row => Assert.False(row.CanClean));
        Assert.Contains(snapshot.Issues, issue => issue.Message.Contains("local fixed-drive"));
    }
    private sealed class FakeBackend : IPrivacyBackend
    {
        public int Recycles, Recent, Empties;
        public int Writes => Recycles + Recent + Empties;
        public bool RecycleFailure, BinFailure;
        public Action? OnRecycle;
        public Task<PrivacySnapshot> PreviewAsync(CancellationToken token) => Task.FromResult(PrivacySnapshot.Empty);
        public Task RecycleAsync(BrowserPrivacyRow row, ScanNode file, nint owner, CancellationToken token)
        { Recycles++; if (RecycleFailure) throw new IOException("Fixture busy file"); OnRecycle?.Invoke(); return Task.CompletedTask; }
        public Task ClearRecentItemsAsync(CancellationToken token) { Recent++; return Task.CompletedTask; }
        public Task EmptyRecycleBinAsync(nint owner, CancellationToken token)
        { Empties++; if (BinFailure) throw new IOException("Fixture shell failure"); return Task.CompletedTask; }
    }
}
