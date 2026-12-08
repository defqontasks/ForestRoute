using System.ComponentModel;
using System.Threading.Channels;
using ForestRoute.Core.Exploration;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class ExplorerControllerTests
{
    [WindowsFact]
    public async Task OldFilesCanFilterRunningScanAndRetainsCancelledResults()
    {
        var old = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        IEnumerable<FileEntry> Entries(CancellationToken token)
        {
            yield return SyntheticFileSystem.File("old.bin") with { LastModifiedUtc = old };
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(15));
            token.ThrowIfCancellationRequested();
        }
        var fs = new SyntheticFileSystem { EnumerateOverride = (_, token) => Entries(token) };
        var frames = new Frames();
        await using var controller = new ExplorerController(frames.Publish, new DirectoryScanner(fs));
        Task scan = controller.StartAsync(SyntheticFileSystem.Root);
        var frame = await frames.Until(value => value.IsScanning && value.Totals?.Files == 1);
        var filter = new OldFilesFilter(OldFileDateField.LastWrite, old.AddYears(1));
        var running = await controller.GetOldFilesAsync(frame.Generation, filter);
        Assert.NotNull(running);
        Assert.Equal(ExplorerState.Scanning, running.State);
        Assert.Equal("old.bin", Assert.Single(running.Files).Node.Name);
        controller.Cancel();
        await scan.WaitAsync(TimeSpan.FromSeconds(3));
        var cancelled = await controller.GetOldFilesAsync(frame.Generation, filter);
        Assert.NotNull(cancelled);
        Assert.Equal(ExplorerState.Cancelled, cancelled.State);
        Assert.Equal(running.Files, cancelled.Files);
    }

    [WindowsFact]
    public async Task OldFilesUsesEntireLatestScanAndRejectsReplacedOrDisposedGenerations()
    {
        var old = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var filter = new OldFilesFilter(OldFileDateField.LastWrite, old.AddYears(1));
        var fs = new SyntheticFileSystem();
        fs.Directories[SyntheticFileSystem.Root] = [SyntheticFileSystem.Directory("nested")];
        fs.Directories[Path.Combine(SyntheticFileSystem.Root, "nested")] =
            [SyntheticFileSystem.File("old.bin") with { LastModifiedUtc = old, LastAccessUtc = old.AddDays(1) },
             SyntheticFileSystem.File("new.bin") with { LastModifiedUtc = old.AddYears(2) }];
        var frames = new Frames();
        await using var controller = new ExplorerController(frames.Publish, new DirectoryScanner(fs));
        Assert.Null(await controller.GetOldFilesAsync(controller.Generation, filter));
        await controller.StartAsync(SyntheticFileSystem.Root);
        var completed = await frames.Until(frame => frame.State == ExplorerState.Completed);
        controller.Search("absent");
        Assert.Empty((await frames.Until(frame => frame.Search == "absent")).Rows);
        var result = await controller.GetOldFilesAsync(completed.Generation, filter);
        Assert.NotNull(result);
        var row = Assert.Single(result.Files);
        Assert.Equal("old.bin", row.Node.Name);
        Assert.Equal(old.AddDays(1), row.Node.LastAccessUtc);
        Assert.True(await controller.RevealFileAsync(result.Generation, row.Id));
        Assert.Contains((await frames.Until(frame => frame.RevealFileId == row.Id)).Rows, item => item.Id == row.Id);
        Assert.Empty((await controller.GetOldFilesAsync(result.Generation, filter, excluded: new HashSet<long> { row.Id }))!.Files);
        fs.Directories[SyntheticFileSystem.Root] = [];
        await controller.StartAsync(SyntheticFileSystem.Root);
        Assert.Null(await controller.GetOldFilesAsync(result.Generation, filter));
        Assert.Empty((await controller.GetOldFilesAsync(controller.Generation, filter))!.Files);
        Assert.Single(result.Files); // Earlier immutable results are unchanged.
        await controller.DisposeAsync();
        Assert.Null(await controller.GetOldFilesAsync(controller.Generation, filter));
    }

    private sealed class Frames
    {
        private readonly Channel<ExplorerFrame> _frames = Channel.CreateUnbounded<ExplorerFrame>();
        public Task Publish(ExplorerFrame frame) { _frames.Writer.TryWrite(frame); return Task.CompletedTask; }
        public async Task<ExplorerFrame> Until(Func<ExplorerFrame, bool> match)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await foreach (var frame in _frames.Reader.ReadAllAsync(timeout.Token))
                if (match(frame)) return frame;
            throw new InvalidOperationException("No matching frame.");
        }
    }

    [WindowsFact]
    public async Task DuplicateSnapshotsAreIndependentOfFiltersAndRejectReplacedGenerations()
    {
        using var fixture = new ScanFixture();
        fixture.File(@"nested\one.bin", 1234);
        fixture.File("two.bin", 1234);
        var frames = new Frames();
        await using var controller = new ExplorerController(frames.Publish);
        Assert.Null(await controller.GetDuplicateSnapshotAsync(controller.Generation));
        await controller.StartAsync(fixture.Root);
        var completed = await frames.Until(f => f.State == ExplorerState.Completed);
        controller.Search("no matches");
        Assert.Empty((await frames.Until(f => f.Search == "no matches")).Rows);
        var snapshot = await controller.GetDuplicateSnapshotAsync(completed.Generation);
        Assert.NotNull(snapshot);
        Assert.Equal(2, snapshot.Nodes.Count(n => !n.IsDirectory));
        var file = snapshot.Nodes.Single(n => n.Name == "one.bin");
        Assert.True(await controller.RevealFileAsync(snapshot.Generation, file.Id));
        var revealed = await frames.Until(f => f.RevealFileId == file.Id);
        Assert.Equal("", revealed.Search);
        Assert.Contains(revealed.Rows, r => r.Id == file.Id);
        await controller.StartAsync(fixture.DirectoryPath("empty"));
        Assert.Null(await controller.GetDuplicateSnapshotAsync(snapshot.Generation));
        Assert.Equal(2, snapshot.Nodes.Count(n => !n.IsDirectory)); // Frozen earlier scan.
        Assert.Single((await controller.GetDuplicateSnapshotAsync(controller.Generation))!.Nodes);
        await controller.DisposeAsync();
        Assert.Null(await controller.GetDuplicateSnapshotAsync(controller.Generation));
    }

    [WindowsFact]
    public async Task NativeFixtureScanPublishesFinalTotalsAndCanNavigateSearchAndRestart()
    {
        using var fixture = new ScanFixture();
        fixture.File(@"branch\leaf.txt", 12345);
        fixture.File("notes.txt", 41);
        var frames = new Frames();
        await using var controller = new ExplorerController(frames.Publish);
        await controller.StartAsync(fixture.Root).WaitAsync(TimeSpan.FromSeconds(10));
        var completed = await frames.Until(f => f.State == ExplorerState.Completed);
        Assert.Equal(12386, completed.Totals!.LogicalBytes);
        Assert.Equal(2, completed.Totals.Files);
        Assert.Equal(completed.Totals.LogicalBytes, completed.Rows[0].LogicalBytes);
        Assert.Equal(completed.Totals.AllocatedBytes, completed.Rows[0].AllocatedBytes);
        var branch = completed.Rows.Single(row => row.Name == "branch");
        controller.Navigate(branch.Id);
        Assert.Equal(2, (await frames.Until(f => f.Breadcrumbs.Count == 2)).Rows.Count);
        controller.Search("NOTES");
        Assert.Equal("notes.txt", Assert.Single((await frames.Until(f => f.Search == "NOTES")).Rows).Name);
        long generation = controller.Generation;
        Task restart = controller.StartAsync(fixture.Root);
        controller.Search("leaf"); // Must survive a not-yet-executed Reset on the worker.
        await restart.WaitAsync(TimeSpan.FromSeconds(10));
        var next = await frames.Until(f => f.Generation > generation && f.Search == "leaf" && !f.IsScanning);
        Assert.Equal("leaf.txt", Assert.Single(next.Rows).Name);
    }

    [WindowsFact]
    public async Task CancelStopsPromptlyRetainsPartialRowsAndLeavesNavigationAvailable()
    {
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IEnumerable<FileEntry> Entries(CancellationToken token)
        {
            yield return SyntheticFileSystem.File("before-cancel", 100);
            waiting.TrySetResult();
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(15));
            token.ThrowIfCancellationRequested();
        }
        var fs = new SyntheticFileSystem { EnumerateOverride = (_, token) => Entries(token) };
        var frames = new Frames();
        await using var controller = new ExplorerController(frames.Publish, new DirectoryScanner(fs));
        Task scan = controller.StartAsync(SyntheticFileSystem.Root);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var live = await frames.Until(f => f.IsScanning && f.Rows.Count == 2);
        Assert.Equal(100, live.Rows[0].LogicalBytes);
        Assert.Equal(100, Assert.Single(live.LargestFiles).LogicalBytes);
        Assert.Equal(100, Assert.Single(live.FileTypes).LogicalBytes);
        Assert.Throws<InvalidOperationException>(() => { _ = controller.StartAsync(SyntheticFileSystem.Root); });
        controller.Cancel();
        await scan.WaitAsync(TimeSpan.FromSeconds(3));
        var cancelled = await frames.Until(f => f.State == ExplorerState.Cancelled);
        Assert.True(cancelled.IsPartial);
        Assert.Equal(2, cancelled.Rows.Count);
        Assert.Equal(1, cancelled.Totals!.Files);
        Assert.Single(cancelled.LargestFiles);
        Assert.Single(cancelled.FileTypes);
        controller.Search("before");
        Assert.Single((await frames.Until(f => f.Search == "before")).Rows);
    }

    [WindowsFact]
    public async Task PublishBackpressureDoesNotBlockScanOrCancellationAndDisposeReleasesPendingPublish()
    {
        var publishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int callbacks = 0;
        var fs = new SyntheticFileSystem();
        fs.Directories[SyntheticFileSystem.Root] = [SyntheticFileSystem.File("one")];
        var controller = new ExplorerController(_ =>
        {
            Interlocked.Increment(ref callbacks);
            publishing.TrySetResult();
            return release.Task;
        }, new DirectoryScanner(fs));
        try
        {
            await publishing.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await controller.StartAsync(SyntheticFileSystem.Root).WaitAsync(TimeSpan.FromSeconds(3));
            controller.Search("one");
            controller.Cancel();
            Assert.Equal(1, Volatile.Read(ref callbacks));
            await controller.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Throws<ObjectDisposedException>(() => { _ = controller.StartAsync(SyntheticFileSystem.Root); });
        }
        finally { release.TrySetResult(); await controller.DisposeAsync(); }
    }

    [WindowsFact]
    public async Task ScannerAndPublisherRunOffCallingThread()
    {
        var result = new TaskCompletionSource<(int Caller, int Scanner, int Publisher)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            int caller = Environment.CurrentManagedThreadId, scannerThread = 0, publisherThread = 0;
            var fs = new SyntheticFileSystem { RootOverride = _ =>
            { scannerThread = Environment.CurrentManagedThreadId; return SyntheticFileSystem.Directory("fixture"); } };
            var frames = new Frames();
            var controller = new ExplorerController(frame =>
            { publisherThread = Environment.CurrentManagedThreadId; return frames.Publish(frame); }, new DirectoryScanner(fs));
            try
            {
                controller.StartAsync(SyntheticFileSystem.Root).GetAwaiter().GetResult();
                frames.Until(f => f.State == ExplorerState.Completed).GetAwaiter().GetResult();
                result.TrySetResult((caller, scannerThread, publisherThread));
            }
            catch (Exception ex) { result.TrySetException(ex); }
            finally { controller.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        }) { IsBackground = true };
        thread.Start();
        var ids = await result.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.NotEqual(ids.Caller, ids.Scanner);
        Assert.NotEqual(ids.Caller, ids.Publisher);
    }

    [WindowsFact]
    public async Task UnreadableRootAndUnexpectedProviderFaultBecomeFailedFrames()
    {
        foreach (bool unreadable in new[] { true, false })
        {
            var fs = new SyntheticFileSystem { RootOverride = _ => unreadable
                ? throw new Win32Exception(5) : throw new InvalidOperationException("provider fault") };
            var frames = new Frames();
            await using var controller = new ExplorerController(frames.Publish, new DirectoryScanner(fs));
            await controller.StartAsync(SyntheticFileSystem.Root).WaitAsync(TimeSpan.FromSeconds(10));
            var failed = await frames.Until(f => f.State == ExplorerState.Failed);
            Assert.True(failed.IsPartial);
            Assert.NotNull(failed.Error);
            Assert.Equal(1, failed.Totals!.Errors);
        }
    }

    [WindowsFact]
    public async Task InvalidPathFailsWithoutCrashingPresenterAndCanBeRetried()
    {
        var frames = new Frames();
        await using var controller = new ExplorerController(frames.Publish, new DirectoryScanner(new SyntheticFileSystem()));
        await controller.StartAsync("").WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull((await frames.Until(f => f.State == ExplorerState.Failed)).Error);
        await controller.StartAsync(SyntheticFileSystem.Root).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null((await frames.Until(f => f.State == ExplorerState.Completed)).Error);
    }

    [HardLinkFact]
    public async Task LargestFilesUsesNativeScanCollapsesHardLinksAndRevealsNestedFile()
    {
        using var fixture = new ScanFixture();
        string large = fixture.File(@"branch\large.bin", 12345);
        fixture.HardLink("alias.bin", large);
        fixture.File("small.txt", 41);
        var frames = new Frames();
        await using var controller = new ExplorerController(frames.Publish);
        await controller.StartAsync(fixture.Root).WaitAsync(TimeSpan.FromSeconds(10));
        var completed = await frames.Until(f => f.State == ExplorerState.Completed);
        Assert.Equal(new long[] { 12345, 41 }, completed.LargestFiles.Select(row => row.LogicalBytes));
        Assert.Equal(1, completed.Totals!.DuplicateHardLinks);
        Assert.Equal(completed.Totals.Files, completed.FileTypes.Sum(type => type.Count));
        Assert.Equal(completed.Totals.LogicalBytes, completed.FileTypes.Sum(type => type.LogicalBytes));
        Assert.Equal(completed.Totals.AllocatedBytes, completed.FileTypes.Sum(type => type.AllocatedBytes));
        Assert.Equal(2, completed.FileTypes.Single(type => type.Extension == ".bin").Count);
        controller.SetFileTypesView("text", FileTypeSort.Count, false);
        var filtered = await frames.Until(f => f.FileTypesFilter == "text");
        Assert.Equal(".txt", Assert.Single(filtered.FileTypes).Extension);
        var row = completed.LargestFiles[0];
        Assert.True(row.AllocatedBytes > 0);
        Assert.NotNull(row.LastModifiedUtc);
        controller.Search("no match");
        await frames.Until(f => f.Search == "no match");
        Assert.True(await controller.RevealFileAsync(completed.Generation, row.Id).WaitAsync(TimeSpan.FromSeconds(3)));
        var revealed = await frames.Until(f => f.RevealFileId == row.Id);
        Assert.Equal(Path.GetDirectoryName(row.Path), revealed.CurrentPath);
        Assert.Equal("", revealed.Search);
        Assert.Contains(revealed.Rows, file => file.Id == row.Id);
        controller.SetLargestFilesLimit(1);
        Assert.Single((await frames.Until(f => f.LargestFilesLimit == 1)).LargestFiles);
        await controller.StartAsync(fixture.DirectoryPath("empty")).WaitAsync(TimeSpan.FromSeconds(10));
        var next = await frames.Until(f => f.Generation != completed.Generation && f.State == ExplorerState.Completed);
        Assert.Empty(next.LargestFiles);
        Assert.Empty(next.FileTypes);
        Assert.Equal(1, next.LargestFilesLimit);
        Assert.False(await controller.RevealFileAsync(completed.Generation, row.Id).WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.False(await controller.RevealFileAsync(next.Generation, 999).WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [WindowsFact]
    public async Task RevealRejectsFutureGenerationAndDisposeReleasesPendingRequest()
    {
        var frames = new Frames();
        var publishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool blockPublish = false;
        var controller = new ExplorerController(frame =>
        {
            if (!blockPublish) return frames.Publish(frame);
            publishing.TrySetResult();
            return release.Task;
        }, new DirectoryScanner(new SyntheticFileSystem()));
        try
        {
            Assert.False(await controller.RevealFileAsync(controller.Generation + 1, 1).WaitAsync(TimeSpan.FromSeconds(3)));
            controller.SetLargestFilesLimit(5); // A future generation must not block the command queue.
            await frames.Until(f => f.LargestFilesLimit == 5);
            blockPublish = true;
            controller.Search("force frame");
            await publishing.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var pending = controller.RevealFileAsync(controller.Generation, 2);
            await controller.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.False(await controller.RevealFileAsync(controller.Generation, 2));
        }
        finally { release.TrySetResult(); await controller.DisposeAsync(); }
    }
}
