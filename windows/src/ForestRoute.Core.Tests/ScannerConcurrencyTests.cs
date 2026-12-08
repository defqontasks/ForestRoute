using System.ComponentModel;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class ScannerConcurrencyTests
{
    [WindowsFact]
    public async Task SyntheticLinksDoNotTraverseAndDedupUsesVolumeAndAll128IdBits()
    {
        var fs = new SyntheticFileSystem();
        fs.Directories[SyntheticFileSystem.Root] =
        [
            new(".", FileAttributes.Directory, 0, 0),
            new("..", FileAttributes.Directory, 0, 0),
            new("junction", FileAttributes.Directory | FileAttributes.ReparsePoint, ScanPolicy.MountPointTag, 999999),
            new("symlink", FileAttributes.Directory | FileAttributes.ReparsePoint, ScanPolicy.SymlinkTag, 999999),
            new("file-link", FileAttributes.ReparsePoint, ScanPolicy.SymlinkTag, 999999),
            SyntheticFileSystem.File("original"), SyntheticFileSystem.File("alias"),
            SyntheticFileSystem.File("other-volume"), SyntheticFileSystem.File("other-high-id"),
        ];
        // These children would inflate totals if either link were followed.
        fs.Directories[Path.Combine(SyntheticFileSystem.Root, "junction")] = [SyntheticFileSystem.File("wrong", 999999)];
        fs.Directories[Path.Combine(SyntheticFileSystem.Root, "symlink")] = [SyntheticFileSystem.File("wrong", 999999)];
        fs.Metadata[Path.Combine(SyntheticFileSystem.Root, "original")] = new(4096, new(1, 42, 10), 2);
        fs.Metadata[Path.Combine(SyntheticFileSystem.Root, "alias")] = new(4096, new(1, 42, 10), 2);
        fs.Metadata[Path.Combine(SyntheticFileSystem.Root, "other-volume")] = new(4096, new(2, 42, 10));
        fs.Metadata[Path.Combine(SyntheticFileSystem.Root, "other-high-id")] = new(4096, new(1, 42, 11));
        await using var scan = new DirectoryScanner(fs).StartScan(SyntheticFileSystem.Root);
        var result = await ScanResults.Read(scan);
        Assert.Equal(8, result.Totals.Nodes);
        Assert.Equal(300, result.Totals.LogicalBytes);
        Assert.Equal(400, result.Totals.NamedLogicalBytes);
        Assert.Equal(12288, result.Totals.AllocatedBytes);
        Assert.Equal(1, result.Totals.DuplicateHardLinks);
        Assert.DoesNotContain(result.Nodes.Values, node => node.Name is "wrong" or "." or "..");
    }

    [WindowsFact]
    public async Task CloudFilesCountOnlyLocalDataAndFailedSizesRemainUnknown()
    {
        var fs = new SyntheticFileSystem();
        fs.Directories[SyntheticFileSystem.Root] =
        [
            new("online", FileAttributes.ReparsePoint | FileAttributes.Offline, ScanPolicy.CloudTag, 1000000),
            // Resident-size behavior remains supported for cloud entries without recall flags.
            // Recall/offline entries now unconditionally contribute zero local bytes.
            new("partial", FileAttributes.ReparsePoint, 0x9000F01A, 1000000),
            new("unknown", FileAttributes.ReparsePoint, ScanPolicy.CloudTag, 1000000),
        ];
        fs.Metadata[Path.Combine(SyntheticFileSystem.Root, "online")] = new(0, new(1, 1, 0));
        fs.Metadata[Path.Combine(SyntheticFileSystem.Root, "partial")] = new(4096, new(1, 2, 0));
        fs.Metadata[Path.Combine(SyntheticFileSystem.Root, "unknown")] = new(null, new(1, 3, 0),
            Error: new ScanError("unknown", "Local allocation", 5, "Access denied"));
        await using var scan = new DirectoryScanner(fs).StartScan(SyntheticFileSystem.Root);
        var result = await ScanResults.Read(scan);
        Assert.Equal(3000000, result.Totals.LogicalBytes);
        Assert.Equal(4096, result.Totals.AllocatedBytes);
        Assert.Equal(1, result.Totals.UnknownSizes);
        Assert.Equal(1, result.Totals.Errors);
        Assert.True(result.Nodes.Values.Single(node => node.Name == "online").Flags.HasFlag(NodeFlags.OnlineOnly));
        Assert.True(result.Nodes.Values.Single(node => node.Name == "partial").Flags.HasFlag(NodeFlags.Partial));
        Assert.Null(result.Nodes.Values.Single(node => node.Name == "unknown").AllocatedSize);
    }

    [WindowsFact]
    public async Task ConcurrentWorkersAreBoundedAndHardLinkWinnerIsAtomic()
    {
        using var workersReady = new CountdownEvent(4);
        using var release = new ManualResetEventSlim();
        var directoryEntries = Enumerable.Range(0, 16).Select(index => SyntheticFileSystem.Directory($"dir{index}")).ToArray();
        int active = 0, peak = 0, entered = 0;
        var fs = new SyntheticFileSystem
        {
            EnumerateOverride = (path, token) => Enumerate(path, token),
            MetadataOverride = (_, entry) => entry.IsDirectory ? new(0) : new(8192, new(7, 123, 456), 16),
        };
        IEnumerable<FileEntry> Enumerate(string path, CancellationToken token)
        {
            if (path == SyntheticFileSystem.Root)
            {
                foreach (FileEntry entry in directoryEntries) yield return entry;
                yield break;
            }
            int now = Interlocked.Increment(ref active);
            int previous;
            do { previous = Volatile.Read(ref peak); }
            while (now > previous && Interlocked.CompareExchange(ref peak, now, previous) != previous);
            try
            {
                if (Interlocked.Increment(ref entered) <= 4) workersReady.Signal();
                release.Wait(token);
                yield return SyntheticFileSystem.File("same-file", 8000);
            }
            finally { Interlocked.Decrement(ref active); }
        }
        await using var scan = new DirectoryScanner(fs).StartScan(SyntheticFileSystem.Root); // Default = 4
        try { Assert.True(await Task.Run(() => workersReady.Wait(TimeSpan.FromSeconds(10)))); }
        finally { release.Set(); }
        var result = await ScanResults.Read(scan);
        Assert.Equal(4, peak);
        Assert.Equal(0, active);
        Assert.Equal(16, entered);
        Assert.Equal(15, result.Totals.DuplicateHardLinks);
        Assert.Equal(8000, result.Totals.LogicalBytes);
        Assert.Equal(8192, result.Totals.AllocatedBytes);
        Assert.Equal(16 * 8000, result.Totals.NamedLogicalBytes);
    }

    [WindowsFact]
    public async Task CancelStopsWorkersAndEmitsExactlyOneTerminalSnapshot()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int active = 0;
        var fs = new SyntheticFileSystem { EnumerateOverride = (_, token) => WaitForCancel(token) };
        IEnumerable<FileEntry> WaitForCancel(CancellationToken token)
        {
            Interlocked.Increment(ref active);
            try
            {
                started.TrySetResult();
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
                token.ThrowIfCancellationRequested();
                yield return SyntheticFileSystem.File("unexpected");
            }
            finally { Interlocked.Decrement(ref active); }
        }
        await using var scan = new DirectoryScanner(fs).StartScan(SyntheticFileSystem.Root);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        scan.Cancel();
        var result = await ScanResults.Read(scan);
        Assert.Equal(ScanState.Cancelled, result.Totals.State);
        Assert.Equal(0, result.Totals.Files);
        Assert.Equal(0, result.Totals.Errors);
        Assert.Equal(0, active);
    }

    [WindowsFact]
    public async Task PreCancelledTokenDoesNotOpenTheRootAndCompletionNeedsNoReader()
    {
        var fs = new SyntheticFileSystem { RootOverride = _ => throw new InvalidOperationException("Must not open") };
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await using var scan = new DirectoryScanner(fs).StartScan(SyntheticFileSystem.Root, cancellationToken: cancellation.Token);
        var totals = await scan.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ScanState.Cancelled, totals.State);
        Assert.Equal(0, totals.Nodes);
        var result = await ScanResults.Read(scan);
        Assert.Single(result.Updates);
    }

    [WindowsFact]
    public async Task EnumerationAndMetadataFailuresPreserveSiblingsAndBadges()
    {
        var fs = new SyntheticFileSystem
        {
            EnumerateOverride = (path, _) => path == SyntheticFileSystem.Root
                ? [SyntheticFileSystem.Directory("denied"), SyntheticFileSystem.File("locked"), SyntheticFileSystem.File("good")]
                : throw new Win32Exception(5),
            MetadataOverride = (_, entry) => entry.Name == "locked" ? throw new Win32Exception(32) :
                entry.IsDirectory ? new(0) : new(4096, new(1, 8, 0)),
        };
        await using var scan = new DirectoryScanner(fs).StartScan(SyntheticFileSystem.Root);
        var result = await ScanResults.Read(scan);
        Assert.Equal(ScanState.Completed, result.Totals.State);
        Assert.Equal(2, result.Totals.Errors);
        Assert.Equal(1, result.Totals.UnknownSizes);
        Assert.Equal(1, result.Totals.UnknownIdentities);
        Assert.Equal(4096, result.Totals.AllocatedBytes);
        var denied = result.Nodes.Values.Single(node => node.Name == "denied");
        Assert.True(denied.Flags.HasFlag(NodeFlags.PermissionDenied));
        Assert.Equal(SkipReason.Unreadable, denied.SkipReason);
        var locked = result.Nodes.Values.Single(node => node.Name == "locked");
        Assert.True(locked.Flags.HasFlag(NodeFlags.Error));
        Assert.False(locked.Flags.HasFlag(NodeFlags.PermissionDenied));
    }

    [WindowsFact]
    public async Task EnumerationFailureAfterPartialResultsRetainsThoseResults()
    {
        var fs = new SyntheticFileSystem
        {
            EnumerateOverride = (_, _) => Partial(),
            MetadataOverride = (_, entry) => entry.IsDirectory ? new(0) : new(4096, new(1, 9, 0)),
        };
        static IEnumerable<FileEntry> Partial()
        {
            yield return SyntheticFileSystem.File("before-error");
            throw new Win32Exception(1237);
        }
        await using var scan = new DirectoryScanner(fs).StartScan(SyntheticFileSystem.Root);
        var result = await ScanResults.Read(scan);
        Assert.Equal(100, result.Totals.LogicalBytes);
        Assert.Equal(4096, result.Totals.AllocatedBytes);
        Assert.Equal(1, result.Totals.Errors);
        Assert.Equal(ScanState.Completed, result.Totals.State);
    }

    [WindowsFact]
    public async Task UnexpectedWorkerFailureTerminatesWithoutHangingOtherWorkers()
    {
        var fs = new SyntheticFileSystem { EnumerateOverride = (_, _) => throw new InvalidOperationException("Provider fault") };
        await using var scan = new DirectoryScanner(fs).StartScan(SyntheticFileSystem.Root);
        var result = await ScanResults.Read(scan);
        Assert.Equal(ScanState.Failed, result.Totals.State);
        Assert.Equal(1, result.Totals.Errors);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65)]
    public void WorkerCountMustBeWithinBounds(int workers)
    {
        if (OperatingSystem.IsWindows())
            Assert.Throws<ArgumentOutOfRangeException>(() => new DirectoryScanner().StartScan(@"C:\", new ScanOptions { WorkerCount = workers }));
    }
}
