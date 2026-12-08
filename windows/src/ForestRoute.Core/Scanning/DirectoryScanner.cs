using System.ComponentModel;
using System.Security;
using System.Threading.Channels;

namespace ForestRoute.Core.Scanning;

/// <summary>A non-elevating Windows directory walker. Instances can start independent scans.</summary>
public sealed class DirectoryScanner
{
    private readonly IScanFileSystem _fileSystem;
    private readonly ScanCacheStore? _cache;
    private readonly IUsnJournal? _journal;

    public DirectoryScanner() : this(new WindowsScanFileSystem(), new ScanCacheStore(), new WindowsUsnJournal()) { }
    internal DirectoryScanner(IScanFileSystem fileSystem, ScanCacheStore? cache = null, IUsnJournal? journal = null)
    { _fileSystem = fileSystem; _cache = cache; _journal = journal; }

    public ScanSession StartScan(string folder, ScanOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The default scanner requires Windows.");
        options ??= new ScanOptions();
        options = options with { Exclusions = ScanExclusions.Normalize(options.Exclusions) };
        ArgumentOutOfRangeException.ThrowIfLessThan(options.WorkerCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.WorkerCount, 64);
        return new ScanSession(WindowsPath.Normalize(folder), options, _fileSystem, cancellationToken, _cache, _journal);
    }
}

/// <summary>
/// Thread-safe scan lifetime. ReadUpdatesAsync is a single-consumer, ordered stream;
/// consume it promptly because pending updates are buffered without dropping nodes.
/// Snapshot can be polled independently. Completion also works without a stream reader.
/// Cancel stops scheduling work; an in-flight synchronous Win32 call must return first.
/// DisposeAsync cancels, joins workers and releases cancellation resources.
/// </summary>
public sealed class ScanSession : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cancellation;
    private readonly Channel<ScanNode> _directories = Channel.CreateUnbounded<ScanNode>();
    private readonly Channel<ScanUpdate> _updates = Channel.CreateUnbounded<ScanUpdate>(
        new UnboundedChannelOptions { AllowSynchronousContinuations = false });
    private readonly Dictionary<FileIdentity, long> _identities = [];
    private IScanFileSystem _fileSystem;
    private readonly ScanCacheStore? _cache;
    private readonly IUsnJournal? _journal;
    private readonly string _root;
    private readonly ScanOptions _options;
    private ScanSnapshot _snapshot = ScanSnapshot.Empty;
    private long _nextId, _sequence, _pendingDirectories;
    private bool _disposed;

    internal ScanSession(string root, ScanOptions options, IScanFileSystem fileSystem, CancellationToken cancellationToken,
        ScanCacheStore? cache = null, IUsnJournal? journal = null)
    {
        _options = options;
        _fileSystem = fileSystem;
        _root = root; _cache = cache; _journal = journal;
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Completion = Task.Run(() => RunAsync(root));
    }

    public Task<ScanSnapshot> Completion { get; }
    public ScanSnapshot Snapshot { get { lock (_gate) return _snapshot; } }

    public IAsyncEnumerable<ScanUpdate> ReadUpdatesAsync(CancellationToken cancellationToken = default) =>
        _updates.Reader.ReadAllAsync(cancellationToken);

    public void Cancel()
    {
        lock (_gate)
        {
            if (!_disposed) _cancellation.Cancel();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Cancel();
        await Completion.ConfigureAwait(false);
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _cancellation.Dispose();
        }
    }

    private async Task<ScanSnapshot> RunAsync(string root)
    {
        ScanState state = ScanState.Completed;
        CancellationToken token = _cancellation.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if (_cache is not null && _journal is not null)
            {
                var cached = new CachedScanFileSystem(root, _options, _fileSystem, _cache, _journal, token);
                _fileSystem = cached;
                lock (_gate) _snapshot = _snapshot with { RefreshStatus = cached.Status };
            }
            try
            {
                FileEntry entry = _fileSystem.ReadEntry(root);
                if (!entry.IsDirectory) throw new IOException("The scan root must be a directory.");
                AddEntry(root, null, entry);
            }
            catch (Exception ex) when (IsFileSystemError(ex))
            {
                AddUnreadableRoot(root, ex);
            }

            if (Interlocked.Read(ref _pendingDirectories) == 0) _directories.Writer.TryComplete();
            // Fixed number of workers over a directory queue, never one task/thread per file.
            Task[] workers = Enumerable.Range(0, _options.WorkerCount)
                .Select(_ => Task.Run(() => WorkAsync(token))).ToArray();
            await Task.WhenAll(workers).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (_fileSystem is CachedScanFileSystem cachedFileSystem)
            {
                cachedFileSystem.Save(Snapshot, token);
                lock (_gate) _snapshot = _snapshot with { RefreshStatus = cachedFileSystem.Status };
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { state = ScanState.Cancelled; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            state = ScanState.Failed;
            lock (_gate) PublishError(null, ToError(root, "Scan", ex));
        }
        finally
        {
            _directories.Writer.TryComplete();
            while (_directories.Reader.TryRead(out _)) { }
            lock (_gate)
            {
                if (state != ScanState.Failed && token.IsCancellationRequested) state = ScanState.Cancelled;
                _snapshot = _snapshot with { State = state };
                Publish(ScanUpdateKind.Completed);
                _updates.Writer.TryComplete();
                _identities.Clear();
            }
        }
        return Snapshot;
    }

    private async Task WorkAsync(CancellationToken token)
    {
        try
        {
            await foreach (ScanNode directory in _directories.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    foreach (FileEntry entry in _fileSystem.Enumerate(directory.Path, token))
                    {
                        token.ThrowIfCancellationRequested();
                        if (entry.Name is "." or "..") continue;
                        AddEntry(Path.Combine(directory.Path, entry.Name), directory.Id, entry);
                    }
                }
                catch (Exception ex) when (IsFileSystemError(ex))
                {
                    lock (_gate) PublishError(directory, ToError(directory.Path, "Enumerate directory", ex));
                }
                finally
                {
                    if (Interlocked.Decrement(ref _pendingDirectories) == 0) _directories.Writer.TryComplete();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch
        {
            // Wake siblings if a programming/provider failure interrupts a worker.
            _directories.Writer.TryComplete();
            throw;
        }
    }

    private void AddEntry(string path, long? parentId, FileEntry entry)
    {
        _cancellation.Token.ThrowIfCancellationRequested();
        if (ScanExclusions.Matches(path, _root, _options.Exclusions)) return;
        FileMetadata metadata;
        try { metadata = _fileSystem.ReadMetadata(path, entry); }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            metadata = new FileMetadata(null, Error: ToError(path, "Read metadata", ex));
        }

        lock (_gate)
        {
            long id = ++_nextId;
            if (metadata.Attributes is { } currentAttributes) entry = entry with { Attributes = currentAttributes };
            // NTFS may leave an alias's directory-entry size stale after another hard link is written.
            if (metadata.LogicalSize is { } currentSize) entry = entry with { LogicalSize = currentSize };
            NodeFlags flags = ScanPolicy.Classify(entry, metadata.AllocatedSize);
            SkipReason skip = ScanPolicy.GetSkipReason(entry, _options);
            bool hasData = !entry.IsDirectory && !(entry.IsReparse && ScanPolicy.IsNameSurrogate(entry.ReparseTag));
            long logical = hasData ? entry.LogicalSize : 0;
            long countedLogical = logical;
            bool notLocal = ScanPolicy.IsNotLocal(entry.Attributes);
            long? allocation = hasData && !notLocal ? metadata.AllocatedSize : 0;
            long? duplicateOf = null;
            // A not-local entry needs neither a data handle nor an identity for byte
            // accounting. Its advertised logical length is still available separately.
            if (hasData && !notLocal)
            {
                if (metadata.LinkCount > 1) flags |= NodeFlags.HardLink;
                if (metadata.Identity is { } identity)
                {
                    if (_identities.TryGetValue(identity, out long first))
                    {
                        duplicateOf = first;
                        flags |= NodeFlags.HardLink | NodeFlags.DuplicateHardLink;
                        allocation = 0;
                        countedLogical = 0;
                    }
                    else _identities.Add(identity, id);
                }
                else flags |= NodeFlags.IdentityUnknown;
                if (allocation is null) flags |= NodeFlags.SizeUnknown;
            }
            if (skip is SkipReason.SystemDirectory or SkipReason.SystemFile) flags |= NodeFlags.Excluded;

            var node = new ScanNode(id, parentId, path, entry.Name, flags, entry.ReparseTag,
                metadata.ReparseTarget, metadata.Identity, logical, countedLogical, allocation,
                duplicateOf, skip, null)
            { LastModifiedUtc = entry.LastModifiedUtc, LastAccessUtc = entry.LastAccessUtc,
              CreatedUtc = entry.CreatedUtc, Attributes = entry.Attributes };
            _snapshot = _snapshot with
            {
                Nodes = _snapshot.Nodes + 1,
                Files = _snapshot.Files + (entry.IsDirectory ? 0 : 1),
                Directories = _snapshot.Directories + (entry.IsDirectory ? 1 : 0),
                LogicalBytes = _snapshot.LogicalBytes + countedLogical,
                NamedLogicalBytes = _snapshot.NamedLogicalBytes + logical,
                AllocatedBytes = _snapshot.AllocatedBytes + (allocation ?? 0),
                DuplicateHardLinks = _snapshot.DuplicateHardLinks + (duplicateOf.HasValue ? 1 : 0),
                UnknownSizes = _snapshot.UnknownSizes + (flags.HasFlag(NodeFlags.SizeUnknown) ? 1 : 0),
                UnknownIdentities = _snapshot.UnknownIdentities + (flags.HasFlag(NodeFlags.IdentityUnknown) ? 1 : 0),
            };
            Publish(ScanUpdateKind.Node, node);
            if (metadata.Error is { } error) PublishError(node, error, unreadableDirectory: false);
            if (entry.IsDirectory && skip == SkipReason.None)
            {
                Interlocked.Increment(ref _pendingDirectories);
                if (!_directories.Writer.TryWrite(node)) Interlocked.Decrement(ref _pendingDirectories);
            }
        }
    }

    private void AddUnreadableRoot(string path, Exception ex)
    {
        lock (_gate)
        {
            var node = new ScanNode(++_nextId, null, path, Path.GetFileName(path), NodeFlags.Directory,
                0, null, null, 0, 0, 0, null, SkipReason.Unreadable, null);
            _snapshot = _snapshot with { Nodes = 1, Directories = 1 };
            Publish(ScanUpdateKind.Node, node);
            PublishError(node, ToError(path, "Read root", ex));
        }
    }

    // Caller holds _gate: node/error updates and snapshots have one total order.
    private void PublishError(ScanNode? node, ScanError error, bool unreadableDirectory = true)
    {
        _snapshot = _snapshot with { Errors = _snapshot.Errors + 1 };
        if (node is not null)
            node = node with
            {
                Flags = node.Flags | NodeFlags.Error | (error.IsPermissionDenied ? NodeFlags.PermissionDenied : NodeFlags.None),
                Error = error,
                SkipReason = unreadableDirectory ? SkipReason.Unreadable : node.SkipReason,
            };
        Publish(ScanUpdateKind.Error, node, error);
    }

    private void Publish(ScanUpdateKind kind, ScanNode? node = null, ScanError? error = null) =>
        _updates.Writer.TryWrite(new ScanUpdate(++_sequence, kind, _snapshot, node, error));

    private static bool IsFileSystemError(Exception ex) =>
        ex is Win32Exception or IOException or UnauthorizedAccessException or SecurityException;

    private static ScanError ToError(string path, string operation, Exception ex) => new(path, operation,
        ex is Win32Exception win32 ? win32.NativeErrorCode : ex is UnauthorizedAccessException or SecurityException ? 5 : null,
        ex.Message);
}
