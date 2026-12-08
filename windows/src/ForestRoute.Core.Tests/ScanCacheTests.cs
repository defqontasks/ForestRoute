using System.Collections.Concurrent;
using System.Text.Json;
using ForestRoute.Core.Scanning;
using Xunit;
using Xunit.Abstractions;

namespace ForestRoute.Core.Tests;

public sealed class ScanCacheTests(ITestOutputHelper output)
{
    private sealed class Journal : IUsnJournal
    {
        public UsnJournalState State = new(7, 0, 100, 0);
        public string? QueryFailure, ReadFailure;
        public List<UsnChange> Changes = [];
        public JournalCheckpoint? ReadCheckpoint;
        public UsnProbe Query(string root) => new("test-volume", QueryFailure is null ? State : null, QueryFailure);
        public UsnChanges Read(string volume, JournalCheckpoint checkpoint, long end, CancellationToken token)
        { token.ThrowIfCancellationRequested(); ReadCheckpoint = checkpoint; return new(Changes, ReadFailure); }
    }

    private sealed class CountingFileSystem : IScanFileSystem
    {
        private readonly WindowsScanFileSystem _inner = new();
        public ConcurrentBag<string> Enumerated = [];
        public Action<string>? BeforeEnumerate;
        public Func<string, FileEntry?>? EntryFixture;
        public FileEntry ReadEntry(string path) => EntryFixture?.Invoke(path) ?? _inner.ReadEntry(path);
        public FileMetadata ReadMetadata(string path, FileEntry entry) => _inner.ReadMetadata(path, entry);
        public IEnumerable<FileEntry> Enumerate(string directory, CancellationToken token)
        { Enumerated.Add(directory); BeforeEnumerate?.Invoke(directory); return _inner.Enumerate(directory, token); }
    }

    private sealed class Setup : IDisposable
    {
        public readonly ScanFixture Fixture = new();
        public readonly Journal Journal = new();
        public readonly CountingFileSystem FileSystem = new();
        public readonly ScanCacheStore Store;
        public string Root { get; }
        public Setup()
        {
            Root = Fixture.DirectoryPath("scan");
            Store = new(Fixture.DirectoryPath("cache"));
        }
        public string File(string path, int size = 4096) => Fixture.File(@"scan\" + path.Replace('/', '\\'), size);
        public async Task<(ScanSnapshot Totals, ScanNode[] Nodes)> Scan(ScanOptions? options = null)
        {
            // New scanner and store on every pass verifies persistence across instances.
            await using var session = new DirectoryScanner(FileSystem, new(Store.DirectoryPath), Journal).StartScan(Root, options);
            var result = await ScanResults.Read(session);
            return (result.Totals, result.Nodes.Values.ToArray());
        }
        public CachedScan Cache() => Store.Load(Root, "test-volume", ScanCacheStore.Policy(new()))!;
        public void Change(string path, string parent)
        {
            var fs = new WindowsScanFileSystem();
            FileIdentity id = fs.ReadMetadata(path, fs.ReadEntry(path)).Identity!.Value;
            FileIdentity directoryId = fs.ReadMetadata(parent, fs.ReadEntry(parent)).Identity!.Value;
            Journal.Changes.Add(new(id.Low, id.High, directoryId.Low, directoryId.High, 100, uint.MaxValue));
            Journal.State = Journal.State with { NextUsn = 200 };
        }
        public void Dispose() => Fixture.Dispose();
    }

    [WindowsFact]
    public async Task PersistentCacheHitRebuildsTreeAndPreservesMetadataWithoutDirectoryWalk()
    {
        using var setup = new Setup();
        setup.File("nested/file.bin");
        // The root is freshly read on both passes. NTFS can update its access/write
        // timestamps during enumeration; freeze only that entry for this cache-equality test.
        // Descendant enumeration, persistence, identities and every assertion remain real.
        var rootEntry = setup.FileSystem.ReadEntry(setup.Root);
        setup.FileSystem.EntryFixture = path => path == setup.Root ? rootEntry : null;
        var first = await setup.Scan();
        var cached = setup.Cache();
        Assert.Equal(3, cached.Entries.Length);
        Assert.All(cached.Entries, entry => Assert.NotNull(entry.Metadata.Identity));
        var file = Assert.Single(cached.Entries, entry => !entry.Entry.IsDirectory);
        Assert.NotNull(file.Entry.LastModifiedUtc);
        Assert.NotNull(file.Entry.LastAccessUtc);
        Assert.NotNull(file.Entry.CreatedUtc);
        Assert.Equal(FileAttributes.Archive, file.Entry.Attributes & FileAttributes.Archive);
        Assert.Equal(Path.Combine(setup.Root, "nested"), file.ParentPath);
        Assert.Equal(new JournalCheckpoint(7, 100), cached.Journal);
        setup.FileSystem.Enumerated.Clear();
        var second = await setup.Scan();
        Assert.StartsWith("Cache hit:", second.Totals.RefreshStatus);
        Assert.Empty(setup.FileSystem.Enumerated);
        Assert.Equal(first.Totals with { RefreshStatus = second.Totals.RefreshStatus }, second.Totals);
        Assert.Equal(first.Nodes.OrderBy(node => node.Path), second.Nodes.OrderBy(node => node.Path));
    }

    [WindowsFact]
    public async Task JournalIdMismatchFallsBackToFullScan()
    {
        using var setup = new Setup();
        setup.File("old");
        await setup.Scan();
        setup.File("new");
        setup.Journal.State = setup.Journal.State with { JournalId = 8 };
        setup.FileSystem.Enumerated.Clear();
        var result = await setup.Scan();
        Assert.Contains("journal ID changed", result.Totals.RefreshStatus);
        Assert.Contains(setup.Root, setup.FileSystem.Enumerated);
        Assert.Contains(result.Nodes, node => node.Name == "new");
        Assert.Null(setup.Journal.ReadCheckpoint);
    }

    [WindowsFact]
    public async Task MissingOrOversizedJournalRangeFallsBack()
    {
        foreach (var state in new[] { new UsnJournalState(7, 101, 200, 0), new(7, 0, 200, 101),
            new(7, 0, 99, 0), new(7, 0, WindowsUsnJournal.MaxDeltaBytes + 101, 0) })
        {
            using var setup = new Setup();
            setup.File("file"); await setup.Scan();
            setup.Journal.State = state;
            setup.FileSystem.Enumerated.Clear();
            var result = await setup.Scan();
            Assert.StartsWith("Full scan: USN journal gap", result.Totals.RefreshStatus);
            Assert.NotEmpty(setup.FileSystem.Enumerated);
            Assert.Null(setup.Journal.ReadCheckpoint);
        }
    }

    [WindowsFact]
    public async Task QueryOrReadAccessDeniedUsesFullWalkAndReportsWhy()
    {
        foreach (bool queryFailure in new[] { true, false })
        {
            using var setup = new Setup();
            setup.File("old"); await setup.Scan(); setup.File("new");
            if (queryFailure) setup.Journal.QueryFailure = "USN access denied; continuing without elevation";
            else setup.Journal.ReadFailure = "USN access denied; continuing without elevation";
            var result = await setup.Scan();
            Assert.Contains("Full scan: USN access denied", result.Totals.RefreshStatus);
            Assert.Contains(result.Nodes, node => node.Name == "new");
        }
    }

    [WindowsFact]
    public async Task ForceFullRescanInvalidatesBeforeWalkingEvenIfScanFails()
    {
        using var setup = new Setup();
        setup.File("old"); await setup.Scan();
        string path = setup.Store.CachePath(setup.Root, "test-volume");
        setup.FileSystem.BeforeEnumerate = _ =>
        {
            Assert.False(System.IO.File.Exists(path));
            throw new UnauthorizedAccessException("test access denied");
        };
        var result = await setup.Scan(new() { ForceFullRescan = true });
        Assert.Contains("forced rescan", result.Totals.RefreshStatus);
        Assert.Equal(1, result.Totals.Errors);
        Assert.False(System.IO.File.Exists(path));
    }

    [WindowsFact]
    public async Task IncrementalRefreshAppliesCreateDeleteSizeAndRenameWithoutWalkingUnchangedBranches()
    {
        using var setup = new Setup();
        string file = setup.File("changed/file", 100);
        string deleted = setup.File("changed/delete", 50);
        setup.File("unchanged/keep", 150);
        await setup.Scan();
        setup.File("changed/file", 200);
        setup.Change(file, Path.GetDirectoryName(file)!);
        System.IO.File.Delete(deleted);
        System.IO.File.Move(file, Path.Combine(setup.Root, "changed", "renamed"));
        setup.File("changed/created", 300);
        setup.FileSystem.Enumerated.Clear();
        var result = await setup.Scan();
        Assert.StartsWith("USN incremental refresh:", result.Totals.RefreshStatus);
        Assert.Equal(650, result.Totals.LogicalBytes);
        Assert.DoesNotContain(Path.Combine(setup.Root, "unchanged"), setup.FileSystem.Enumerated);
        Assert.Contains(result.Nodes, node => node.Name == "renamed");
        Assert.DoesNotContain(result.Nodes, node => node.Name is "delete" or "file");
        Assert.Equal(new JournalCheckpoint(7, 100), setup.Journal.ReadCheckpoint);
        Assert.Equal(new JournalCheckpoint(7, 200), setup.Cache().Journal);
        var full = await setup.Scan(new() { ForceFullRescan = true });
        Assert.Equal(result.Totals with { RefreshStatus = full.Totals.RefreshStatus }, full.Totals);
    }

    [WindowsFact]
    public async Task DirectoryRenameRebuildsDescendantPathsAndRemovesOldCacheEntries()
    {
        using var setup = new Setup();
        setup.File("old/sub/file", 123);
        string old = Path.Combine(setup.Root, "old");
        await setup.Scan(); setup.Change(old, setup.Root);
        Directory.Move(old, Path.Combine(setup.Root, "renamed"));
        var result = await setup.Scan();
        Assert.Contains(result.Nodes, node => node.Path.EndsWith(@"renamed\sub\file"));
        Assert.DoesNotContain(setup.Cache().Entries, entry => entry.Path.Contains(@"\old"));
        Assert.Equal(123, result.Totals.LogicalBytes);
    }

    [HardLinkFact]
    public async Task IncrementalHardLinkChangeRefreshesAllAliasesAndStillCountsBytesOnce()
    {
        using var setup = new Setup();
        string original = setup.File("one/original", 100);
        string alias = setup.Fixture.HardLink(@"scan\two\alias", original);
        await setup.Scan();
        setup.File("one/original", 200);
        setup.Change(original, Path.GetDirectoryName(original)!);
        var result = await setup.Scan();
        Assert.Equal(200, result.Totals.LogicalBytes);
        Assert.Equal(400, result.Totals.NamedLogicalBytes);
        Assert.Equal(1, result.Totals.DuplicateHardLinks);
        System.IO.File.Delete(original);
        var afterDelete = await setup.Scan();
        Assert.Equal(200, afterDelete.Totals.LogicalBytes);
        Assert.Equal(0, afterDelete.Totals.DuplicateHardLinks);
        Assert.Contains(afterDelete.Nodes, node => node.Path == alias && node.CountedLogicalSize == 200);
    }

    [JunctionFact]
    public async Task DirectoryReplacedByJunctionNeverReplaysOrFollowsCachedDescendants()
    {
        using var setup = new Setup();
        string content = setup.File("directory/file");
        string directory = Path.GetDirectoryName(content)!;
        await setup.Scan(); setup.Change(directory, setup.Root);
        System.IO.File.Delete(content); Directory.Delete(directory);
        setup.Fixture.Junction("scan/directory", setup.Root);
        var result = await setup.Scan();
        Assert.Equal(2, result.Totals.Nodes);
        Assert.Equal(SkipReason.ReparsePoint, Assert.Single(result.Nodes, node => node.Name == "directory").SkipReason);
        Assert.DoesNotContain(result.Nodes, node => node.Name == "file");
    }

    [WindowsFact]
    public async Task UserExclusionsAreHonouredOnFullAndCachedScansAndChangesRebuildCache()
    {
        using var setup = new Setup();
        setup.File("secret/hidden"); setup.File("keep.tmp"); setup.File("visible.txt", 123);
        var options = new ScanOptions { Exclusions = ["SECRET", "*.tmp"], SkipSystemDirectories = false };
        foreach (int _ in Enumerable.Range(0, 2))
        {
            var result = await setup.Scan(options);
            Assert.Equal(123, result.Totals.LogicalBytes);
            Assert.DoesNotContain(result.Nodes, node => node.Name is "secret" or "hidden" or "keep.tmp");
            Assert.DoesNotContain(Path.Combine(setup.Root, "secret"), setup.FileSystem.Enumerated);
        }
        var changed = await setup.Scan(options with { Exclusions = [] });
        Assert.StartsWith("Full scan:", changed.Totals.RefreshStatus);
        Assert.Contains(changed.Nodes, node => node.Name == "hidden");
    }

    [WindowsFact]
    public async Task RelativeAndAbsolutePathExclusionsRespectDirectoryBoundaries()
    {
        using var setup = new Setup();
        setup.File("one/exclude/file"); setup.File("two/exclude/file", 100);
        setup.File("absolute/file"); setup.File("absolute-other/file", 200);
        var result = await setup.Scan(new() { Exclusions = [@"one\exclude", Path.Combine(setup.Root, "absolute")] });
        Assert.Equal(300, result.Totals.LogicalBytes);
    }

    [WindowsFact]
    public async Task ProviderChangesInvalidateCacheAndKeepUserGlobsOnTheNextScan()
    {
        using var setup = new Setup();
        setup.File("OneDrive/local.txt", 100);
        setup.File("Dropbox/local.txt", 200);
        setup.File("local.txt", 300);
        setup.File("ignore.tmp", 400);
        ScanOptions Options(CloudStorageExclusions providers) => new()
        { Exclusions = providers.GetRules(setup.Root, _ => null).Concat(["*.tmp"]).ToArray() };

        var excluded = Options(new());
        Assert.Equal(300, (await setup.Scan(excluded)).Totals.LogicalBytes);
        var hit = await setup.Scan(excluded);
        Assert.StartsWith("Cache hit:", hit.Totals.RefreshStatus);
        Assert.Equal(300, hit.Totals.LogicalBytes);
        var included = await setup.Scan(Options(new() { OneDrive = false }));
        Assert.StartsWith("Full scan:", included.Totals.RefreshStatus);
        Assert.Equal(400, included.Totals.LogicalBytes);
        Assert.DoesNotContain(included.Nodes, node => node.Name is "Dropbox" or "ignore.tmp");
        var allIncluded = await setup.Scan(Options(CloudStorageExclusions.SetAll(false)));
        Assert.StartsWith("Full scan:", allIncluded.Totals.RefreshStatus);
        Assert.Equal(600, allIncluded.Totals.LogicalBytes);
        var restored = await setup.Scan(excluded);
        Assert.StartsWith("Full scan:", restored.Totals.RefreshStatus);
        Assert.Equal(300, restored.Totals.LogicalBytes);
    }

    [WindowsFact]
    public async Task CorruptCacheFallsBackAndIncompleteScanDoesNotReplaceGoodCheckpoint()
    {
        using var setup = new Setup();
        setup.File("one/file"); await setup.Scan();
        string path = setup.Store.CachePath(setup.Root, "test-volume");
        System.IO.File.WriteAllText(path, "{broken");
        var repaired = await setup.Scan();
        Assert.StartsWith("Full scan: cache unavailable", repaired.Totals.RefreshStatus);
        var good = System.IO.File.ReadAllBytes(path);
        setup.Journal.ReadFailure = "USN read failed";
        setup.FileSystem.BeforeEnumerate = _ => throw new UnauthorizedAccessException("test");
        var failed = await setup.Scan();
        Assert.NotEqual(0, failed.Totals.Errors);
        Assert.Equal(good, System.IO.File.ReadAllBytes(path));
    }

    [WindowsFact]
    public async Task CacheKeysSeparateRootsAndVolumesAndInvalidGraphIsRejected()
    {
        using var setup = new Setup();
        setup.File("file"); await setup.Scan();
        Assert.NotEqual(setup.Store.CachePath(setup.Root, "volume-a"), setup.Store.CachePath(setup.Root, "volume-b"));
        Assert.NotEqual(setup.Store.CachePath(setup.Root, "test-volume"), setup.Store.CachePath(setup.Root + "-other", "test-volume"));
        var cache = setup.Cache();
        var invalid = cache with { Entries = cache.Entries.Select(entry => entry.ParentPath is null ? entry :
            entry with { Path = @"C:\outside\file", ParentPath = @"C:\outside" }).ToArray() };
        System.IO.File.WriteAllText(setup.Store.CachePath(setup.Root, "test-volume"), JsonSerializer.Serialize(invalid));
        Assert.Null(setup.Cache());
        Assert.StartsWith("Full scan:", (await setup.Scan()).Totals.RefreshStatus);
    }

    [WindowsFact]
    public void VolumeRootCacheAndExclusionKeepRootSeparator()
    {
        using var setup = new Setup();
        const string root = @"C:\";
        var cache = new CachedScan(1, root, "volume", ScanCacheStore.Policy(new()), new(1, 100),
        [
            new(root, null, SyntheticFileSystem.Directory(root), new(0, new(1, 1, 0)), true),
            new(@"C:\file", root, SyntheticFileSystem.File("file"), new(100, new(1, 2, 0)), false),
        ]);
        setup.Store.Save(cache, CancellationToken.None);
        Assert.NotNull(setup.Store.Load(root, "volume", cache.Policy));
        var exclusions = ScanExclusions.Normalize([root]);
        Assert.Equal(root, Assert.Single(exclusions));
        Assert.True(ScanExclusions.Matches(@"C:\folder\file", root, exclusions));
    }

    [WindowsFact]
    public async Task CancelledRefreshKeepsPreviousCheckpoint()
    {
        using var setup = new Setup();
        setup.File("folder/file"); await setup.Scan();
        string cachePath = setup.Store.CachePath(setup.Root, "test-volume");
        byte[] previous = System.IO.File.ReadAllBytes(cachePath);
        setup.Journal.ReadFailure = "journal unavailable";
        using var cancellation = new CancellationTokenSource();
        setup.FileSystem.BeforeEnumerate = _ => cancellation.Cancel();
        await using var session = new DirectoryScanner(setup.FileSystem, setup.Store, setup.Journal)
            .StartScan(setup.Root, cancellationToken: cancellation.Token);
        Assert.Equal(ScanState.Cancelled, (await ScanResults.Read(session)).Totals.State);
        Assert.Equal(previous, System.IO.File.ReadAllBytes(cachePath));
    }

    [WindowsFact]
    public async Task NativeJournalEitherRefreshesOrExplainsNonElevatedFallback()
    {
        using var setup = new Setup();
        string path = setup.File("file", 100);
        var native = new WindowsUsnJournal();
        var probe = native.Query(setup.Root);
        async Task<ScanSnapshot> Scan()
        {
            await using var session = new DirectoryScanner(setup.FileSystem, setup.Store, native).StartScan(setup.Root);
            return (await ScanResults.Read(session)).Totals;
        }
        Assert.Equal(100, (await Scan()).LogicalBytes);
        System.IO.File.WriteAllBytes(path, new byte[200]);
        var result = await Scan();
        output.WriteLine("Native USN probe: " + (probe.Failure ?? "journal handle opened"));
        output.WriteLine("Native refresh: " + result.RefreshStatus);
        Assert.Equal(200, result.LogicalBytes);
        Assert.Equal(0, result.Errors);
        if (probe.State is null) Assert.Contains(probe.Failure!, result.RefreshStatus);
        else Assert.True(result.RefreshStatus!.StartsWith("USN incremental refresh:") || result.RefreshStatus.StartsWith("Full scan:"));
    }
}
