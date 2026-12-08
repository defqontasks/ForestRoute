using System.Collections.Concurrent;
using ForestRoute.Core.Scanning;
using ForestRoute.Core.Duplicates;
using ForestRoute.Core.Comparison;
using ForestRoute.Core.Exporting;

namespace ForestRoute.Core.Exploration;

/// <summary>
/// Window-independent scan/presentation wiring. The callback runs on a worker: the host
/// must await dispatch to its UI thread. At most one bounded frame is in flight.
/// </summary>
public sealed class ExplorerController : IAsyncDisposable
{
    private readonly object _gate = new();
    // UI commands never acquire the potentially expensive tree/presentation lock.
    private readonly object _treeGate = new();
    private readonly ExplorerTree _tree = new();
    private readonly DirectoryScanner _scanner;
    private readonly Func<ExplorerFrame, Task> _publish;
    private readonly ConcurrentQueue<(long Generation, Action<ExplorerTree> Apply)> _commands = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _presenter;
    private CancellationTokenSource? _scanCancellation;
    private Task _scan = Task.CompletedTask;
    private bool _dirty = true, _disposed;
    private long _generation, _treeGeneration;
    private ScanOptions _snapshotOptions = new();
    private DateTimeOffset? _completedAt;
    private DateTimeOffset _startedAt;

    public long Generation => Interlocked.Read(ref _generation);

    public ExplorerController(Func<ExplorerFrame, Task> publish) : this(publish, new DirectoryScanner()) { }
    internal ExplorerController(Func<ExplorerFrame, Task> publish, DirectoryScanner scanner)
    {
        _publish = publish;
        _scanner = scanner;
        _presenter = Task.Run(PresentAsync);
    }

    public Task StartAsync(string root, ScanOptions? options = null)
    {
        options = (options ?? new()) with { Exclusions = ScanExclusions.Normalize(options?.Exclusions ?? []) };
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_scan.IsCompleted) throw new InvalidOperationException("Cancel the current scan before starting another.");
            _scanCancellation?.Dispose();
            _scanCancellation = new CancellationTokenSource();
            long generation = Interlocked.Increment(ref _generation);
            CancellationToken token = _scanCancellation.Token;
            _scan = Task.Run(async () =>
            {
                lock (_treeGate)
                {
                    _tree.Reset(root);
                    _treeGeneration = generation;
                    _snapshotOptions = options;
                    _completedAt = null;
                    _startedAt = DateTimeOffset.UtcNow;
                    _dirty = true;
                }
                await ScanAsync(root, options, token).ConfigureAwait(false);
            });
            return _scan;
        }
    }

    public void Cancel()
    {
        lock (_gate)
        {
            if (_disposed || _scan.IsCompleted) return;
            _scanCancellation?.Cancel();
            Command(tree => tree.Cancelling());
        }
    }
    private void Command(Action<ExplorerTree> apply) => _commands.Enqueue((Generation, apply));
    public void Navigate(long id) => Command(tree => tree.Navigate(id));
    public void Toggle(long id) => Command(tree => tree.Toggle(id));
    public void Search(string query) => Command(tree => tree.Search(query));
    public void ChangePage(int delta) => Command(tree => tree.Page(delta));
    public void SetSizeDisplay(bool allocated) => Command(tree => tree.SetSizeDisplay(allocated));
    public void SortSize(bool descending) => Command(tree => tree.SortSize(descending));
    public void SetLargestFilesLimit(int limit) => Command(tree => tree.SetLargestFilesLimit(limit));
    public void SetFileTypesView(string filter, FileTypeSort sort, bool descending) =>
        Command(tree => tree.SetFileTypesView(filter, sort, descending));

    public Task<bool> RevealFileAsync(long generation, long id) =>
        RevealAsync(generation, tree => tree.RevealFile(id));

    public Task<bool> RevealNodeAsync(long generation, long id) =>
        RevealAsync(generation, tree => tree.RevealNode(id));

    // Only requested by the visible Old Files page; no extra per-node index or I/O.
    public Task<OldFilesResult?> GetOldFilesAsync(long generation, OldFilesFilter filter, int page = 0,
        IReadOnlySet<long>? excluded = null, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        (ExplorerState State, ScanNode[] Nodes) source;
        lock (_treeGate)
        {
            if (_lifetime.IsCancellationRequested || generation != Generation || generation != _treeGeneration)
                return null;
            cancellationToken.ThrowIfCancellationRequested();
            source = _tree.OldFilesSource();
        }
        if (source.State == ExplorerState.Empty) return null;
        var result = OldFilesResult.Create(generation, source.State, source.Nodes, filter, page, excluded, cancellationToken);
        return _lifetime.IsCancellationRequested || generation != Generation ? null : result;
    }, cancellationToken);

    public Task<ExportReport?> GetExportReportAsync(long generation, ExportView view,
        CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        ScanReportSource? source;
        ScanOptions options;
        DateTimeOffset startedAt;
        DateTimeOffset? completedAt;
        lock (_treeGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_lifetime.IsCancellationRequested || generation != Generation || generation != _treeGeneration) return null;
            source = _tree.ReportSource(view);
            options = _snapshotOptions;
            startedAt = _startedAt;
            completedAt = _completedAt;
        }
        if (source is null) return null;
        var report = ExportReports.Scan(source, view, startedAt, completedAt, options, cancellationToken);
        return _lifetime.IsCancellationRequested || generation != Generation ? null : report;
    }, cancellationToken);

    // Capture only on request and only after the terminal scan update. Projection and
    // serialization do not add indexes or I/O to the scanner's per-node path.
    public Task<SavedScanSnapshot?> GetComparisonSnapshotAsync(long generation,
        CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        DuplicateScanSnapshot? source;
        ScanOptions options;
        DateTimeOffset? completedAt;
        lock (_treeGate)
        {
            if (_lifetime.IsCancellationRequested || generation != Generation || generation != _treeGeneration) return null;
            source = _tree.DuplicateSnapshot(generation);
            options = _snapshotOptions;
            completedAt = _completedAt;
        }
        if (source?.State != ExplorerState.Completed || completedAt is null) return null;
        var snapshot = SavedScanSnapshot.Capture(source.Root, source.Nodes, options, completedAt.Value, cancellationToken);
        return _lifetime.IsCancellationRequested || generation != Generation ? null : snapshot;
    }, cancellationToken);

    // Copy references only on explicit request, never on each presentation frame.
    public Task<DuplicateScanSnapshot?> GetDuplicateSnapshotAsync(long generation) => Task.Run(() =>
    {
        lock (_treeGate)
        {
            if (_lifetime.IsCancellationRequested || generation != Generation || generation != _treeGeneration) return null;
            return _tree.DuplicateSnapshot(generation);
        }
    });

    // Requested only by the visible map, at most once a second during scans. Projection
    // stays off the dispatcher, shares existing totals, and does not add scan-time indexes.
    public Task<VisualMapSnapshot?> GetVisualMapAsync(long generation, bool allocated, int depth = 3, long? rootId = null) => Task.Run(() =>
    {
        lock (_treeGate)
        {
            if (_lifetime.IsCancellationRequested || generation != Generation || generation != _treeGeneration)
                return null;
            var root = _tree.VisualMap(allocated, depth, rootId);
            return root is null ? null : new VisualMapSnapshot(generation, allocated, root);
        }
    });

    private async Task<bool> RevealAsync(long generation, Func<ExplorerTree, bool> reveal)
    {
        if (generation != Generation || _lifetime.IsCancellationRequested) return false;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _commands.Enqueue((generation, tree => completion.TrySetResult(reveal(tree))));
        // A new scan can discard commands for the previous generation. Do not leave a
        // pending UI action behind when that happens or when the window closes.
        while (!completion.Task.IsCompleted)
        {
            if (generation != Generation || _lifetime.IsCancellationRequested) return false;
            await Task.WhenAny(completion.Task, Task.Delay(50)).ConfigureAwait(false);
        }
        return generation == Generation && !_lifetime.IsCancellationRequested &&
            await completion.Task.ConfigureAwait(false);
    }

    private async Task ScanAsync(string root, ScanOptions? options, CancellationToken token)
    {
        try
        {
            await using ScanSession session = _scanner.StartScan(root, options, token);
            // Drain even after cancellation: the terminal snapshot and partial nodes are retained.
            await foreach (ScanUpdate update in session.ReadUpdatesAsync().ConfigureAwait(false))
            {
                lock (_treeGate)
                {
                    _tree.Apply(update);
                    if (update.Kind == ScanUpdateKind.Completed) _completedAt = DateTimeOffset.UtcNow;
                    _dirty = true;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lock (_treeGate) { _tree.Fail(ex.Message); _dirty = true; }
        }
    }

    private async Task PresentAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(150));
        try
        {
            while (await timer.WaitForNextTickAsync(_lifetime.Token).ConfigureAwait(false))
            {
                ExplorerFrame? frame = null;
                lock (_treeGate)
                {
                    // A command issued just after Start must wait for the worker's Reset.
                    while (_commands.TryPeek(out var next) && next.Generation <= _treeGeneration)
                    {
                        if (_commands.TryDequeue(out var command) && command.Generation == _treeGeneration)
                        { command.Apply(_tree); _dirty = true; }
                    }
                    if (_dirty) { frame = _tree.Frame() with { Generation = _treeGeneration }; _dirty = false; }
                }
                if (frame is not null)
                    await _publish(frame).WaitAsync(_lifetime.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _scanCancellation?.Cancel();
            _lifetime.Cancel();
        }
        await Task.WhenAll(_scan, _presenter).ConfigureAwait(false);
        _scanCancellation?.Dispose();
        _lifetime.Dispose();
    }
}
